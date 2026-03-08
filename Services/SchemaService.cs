using Microsoft.Data.SqlClient;
using System.Text;

namespace AiSqlPilot.Services
{
    /// <summary>
    /// Loads DB schema and FK relationships at startup.
    /// Exposes both text chunks (for vector store) and structured FK data
    /// (for JoinGraphService) so joins are never guessed from text parsing.
    /// </summary>
    public class SchemaService
    {
        private readonly string _connectionString;

        // Full schema text (for backward compatibility)
        public string CachedSchema { get; private set; } = "";

        // Per-table text chunks for vector store embedding
        public Dictionary<string, string> TableChunks { get; private set; } = new();

        // Structured FK relationships — consumed directly by JoinGraphService.
        // Each entry: (ChildTable, ChildColumn, ParentTable, ParentColumn)
        public List<ForeignKeyRelationship> ForeignKeys { get; private set; } = new();

        public SchemaService(IConfiguration config)
        {
            _connectionString = config.GetConnectionString("DefaultConnection")
                ?? throw new InvalidOperationException("Connection string 'DefaultConnection' is not configured.");
            LoadSchema();
        }

        private void LoadSchema()
        {
            using var connection = new SqlConnection(_connectionString);
            connection.Open();

            var columns = GetColumns(connection);
            ForeignKeys = GetForeignKeys(connection);

            BuildChunks(columns, ForeignKeys);
        }

        // -------------------------------------------------------
        // STEP 1: Load columns
        // -------------------------------------------------------
        private Dictionary<string, List<(string Column, string Type)>>
            GetColumns(SqlConnection connection)
        {
            var result = new Dictionary<string, List<(string, string)>>();

            const string query = @"
                SELECT TABLE_NAME, COLUMN_NAME, DATA_TYPE
                FROM INFORMATION_SCHEMA.COLUMNS
                ORDER BY TABLE_NAME, ORDINAL_POSITION;";

            using var cmd = new SqlCommand(query, connection);
            using var reader = cmd.ExecuteReader();

            while (reader.Read())
            {
                var table = reader.GetString(0);
                var column = reader.GetString(1);
                var type = reader.GetString(2);

                if (!result.ContainsKey(table))
                    result[table] = new();

                result[table].Add((column, type));
            }

            return result;
        }

        // -------------------------------------------------------
        // STEP 2: Load FK relationships as structured objects.
        // This is the single source of truth for join metadata.
        // -------------------------------------------------------
        private List<ForeignKeyRelationship> GetForeignKeys(SqlConnection connection)
        {
            var result = new List<ForeignKeyRelationship>();

            const string query = @"
                SELECT
                    tp.name AS ChildTable,
                    cp.name AS ChildColumn,
                    tr.name AS ParentTable,
                    cr.name AS ParentColumn
                FROM sys.foreign_keys fk
                INNER JOIN sys.foreign_key_columns fkc
                    ON fk.object_id = fkc.constraint_object_id
                INNER JOIN sys.tables tp
                    ON fkc.parent_object_id = tp.object_id
                INNER JOIN sys.columns cp
                    ON fkc.parent_object_id = cp.object_id
                    AND fkc.parent_column_id = cp.column_id
                INNER JOIN sys.tables tr
                    ON fkc.referenced_object_id = tr.object_id
                INNER JOIN sys.columns cr
                    ON fkc.referenced_object_id = cr.object_id
                    AND fkc.referenced_column_id = cr.column_id
                ORDER BY tp.name;";

            using var cmd = new SqlCommand(query, connection);
            using var reader = cmd.ExecuteReader();

            while (reader.Read())
            {
                result.Add(new ForeignKeyRelationship
                {
                    ChildTable = reader.GetString(0),
                    ChildColumn = reader.GetString(1),
                    ParentTable = reader.GetString(2),
                    ParentColumn = reader.GetString(3),
                    Source = "fk-constraint"
                });
            }

            // Log at startup so FK relationships are visible
            Console.WriteLine("====== FK RELATIONSHIPS ======");
            foreach (var fk in result)
                Console.WriteLine($"  {fk.ChildTable}.{fk.ChildColumn} → {fk.ParentTable}.{fk.ParentColumn}");
            Console.WriteLine("==============================");

            return result;
        }

        // -------------------------------------------------------
        // STEP 3: Build text chunks for vector store
        // -------------------------------------------------------
        private void BuildChunks(
            Dictionary<string, List<(string Column, string Type)>> columns,
            List<ForeignKeyRelationship> foreignKeys)
        {
            // Group FKs by child table for quick lookup
            var fkByTable = foreignKeys
                .GroupBy(fk => fk.ChildTable, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

            var fullSchemaBuilder = new StringBuilder();

            foreach (var table in columns.Keys)
            {
                var chunk = new StringBuilder();

                chunk.AppendLine($"Table: {table}");
                chunk.AppendLine();
                chunk.AppendLine("Columns:");

                foreach (var col in columns[table])
                    chunk.AppendLine($"- {col.Column} ({col.Type})");

                if (fkByTable.TryGetValue(table, out var rels) && rels.Any())
                {
                    chunk.AppendLine();
                    chunk.AppendLine("Relationships:");

                    foreach (var fk in rels)
                        chunk.AppendLine($"- {fk.ChildColumn} → {fk.ParentTable}.{fk.ParentColumn}");
                }

                var chunkText = chunk.ToString();
                TableChunks[table] = chunkText;

                fullSchemaBuilder.AppendLine(chunkText);
                fullSchemaBuilder.AppendLine("----------------------------------");
            }

            CachedSchema = fullSchemaBuilder.ToString();
        }
    }

    /// <summary>
    /// Structured FK relationship — used directly by JoinGraphService.
    /// </summary>
    public class ForeignKeyRelationship
    {
        public string ChildTable { get; init; } = "";  // table that owns the FK
        public string ChildColumn { get; init; } = "";  // FK column on child
        public string ParentTable { get; init; } = "";  // referenced table
        public string ParentColumn { get; init; } = "";  // referenced PK column
        public string Source { get; init; } = "";
    }
}