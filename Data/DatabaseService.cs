using Dapper;
using Microsoft.Data.SqlClient;
using System.Data;

namespace AiSqlPilot.Data
{
    public class DatabaseService
    {
        private readonly string _connectionString;

        public DatabaseService(IConfiguration config)
        {
            _connectionString = config.GetConnectionString("DefaultConnection")
                ?? throw new InvalidOperationException("Connection string 'DefaultConnection' is not configured.");
        }

        /// <summary>
        /// Executes a SQL query and returns the results as a dynamic collection.
        /// </summary>
        public async Task<IEnumerable<dynamic>> ExecuteQueryAsync(string sql)
        {
            // Use the resolved _connectionString field — not _configuration (which is not stored).
            using IDbConnection db = new SqlConnection(_connectionString);
            return await db.QueryAsync(sql);
        }

        /// <summary>
        /// Validates SQL syntax by executing inside a rolled-back transaction.
        /// Returns (true, null) on success, or (false, errorMessage) on failure.
        /// </summary>
        public async Task<(bool IsValid, string? Error)> ValidateQueryAsync(string sql)
        {
            using var connection = new SqlConnection(_connectionString);
            await connection.OpenAsync();
            using var transaction = connection.BeginTransaction();

            try
            {
                using var command = new SqlCommand(sql, connection, transaction);
                command.CommandTimeout = 10;

                using var reader = await command.ExecuteReaderAsync();
                reader.GetSchemaTable();
                reader.Close();

                transaction.Rollback();
                return (true, null);
            }
            catch (Exception ex)
            {
                try
                {
                    transaction.Rollback();
                }
                catch { }

                // Surface the actual SQL Server error message to the caller.
                return (false, ex.Message);
            }
        }
    }
}