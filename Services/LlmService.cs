using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AiSqlPilot.Services
{
    public class LlmService
    {
        private readonly HttpClient _httpClient;

        public LlmService(HttpClient httpClient)
        {
            _httpClient = httpClient;
        }

        public async Task<string> GenerateQueryPlanAsync(
            string question,
            string schema,
            SchemaService schemaService,
            JoinGraphService joinGraph)
        {
            var columnList = BuildColumnList(schemaService);
            var joinList = BuildJoinList(joinGraph);
            var baseTableHint = InferBaseTable(schemaService, question);

            string prompt = $@"
You are a strict SQL query planner. Output ONLY valid JSON. No SQL. No explanations.

============================================================
EXACT COLUMN NAMES - YOU MUST USE ONLY THESE, VERBATIM:
============================================================
{columnList}

============================================================
VALID JOIN PATHS - YOU MUST USE ONLY THESE, VERBATIM:
============================================================
{joinList}

============================================================
OUTPUT FORMAT (copy exactly, fill in values):
============================================================
{{
  ""BaseTable"": string,
  ""Joins"": [
    {{
      ""Table"": string,
      ""LeftColumn"": string,
      ""RightColumn"": string,
      ""Type"": string
    }}
  ],
  ""Select"": [ string ],
  ""Aggregations"": [
    {{
      ""Type"": string,
      ""Column"": string,
      ""Alias"": string
    }}
  ],
  ""GroupBy"": [ string ]
}}

============================================================
RULES - VIOLATIONS CAUSE REJECTION:
============================================================
1. BaseTable MUST be one of the table names listed above.
   Recommended BaseTable for this query: {baseTableHint}

2. Select MUST contain ONLY column names from the EXACT COLUMN NAMES list above.
   - No functions. No aliases. No expressions. No parentheses.
   - Every column must be fully qualified exactly as listed: Table.Column

3. Aggregations: place COUNT, AVG, MAX, MIN, SUM, STRING_AGG here - NOT in Select.
   - Column must be fully qualified exactly as listed above.
   - STRING_AGG does NOT support DISTINCT. Do not use DISTINCT inside STRING_AGG.

4. GroupBy MUST include every column in Select (when Aggregations is non-empty).
   GroupBy MUST also include the primary key column of the BaseTable.

5. Joins: copy ONLY from the VALID JOIN PATHS list above. Do not invent join columns.

6. Do NOT invent column names. If a column is not in the list above, do not use it.

============================================================
DATABASE SCHEMA (for reference only - column names above are authoritative):
============================================================
{schema}

============================================================
USER QUESTION:
============================================================
{question}

Remember: Output ONLY the JSON object. No text before or after.
";
            return await QueryPlanAsync(prompt);
        }

        // -------------------------------------------------------
        // Build column list from real schema
        // -------------------------------------------------------
        private string BuildColumnList(SchemaService schemaService)
        {
            var sb = new StringBuilder();

            foreach (var (tableName, chunkText) in schemaService.TableChunks)
            {
                var lines = chunkText.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                bool inCols = false;

                foreach (var line in lines)
                {
                    var t = line.Trim();

                    if (t.Equals("Columns:", StringComparison.OrdinalIgnoreCase)) { inCols = true; continue; }
                    if (t.Equals("Relationships:", StringComparison.OrdinalIgnoreCase) ||
                        t.StartsWith("Table:")) { inCols = false; continue; }

                    if (!inCols || !t.StartsWith("-")) continue;

                    var colPart = t.TrimStart('-').Trim();
                    var colName = colPart.Contains('(')
                        ? colPart[..colPart.IndexOf('(')].Trim()
                        : colPart.Trim();

                    if (!string.IsNullOrWhiteSpace(colName))
                        sb.AppendLine($"  {tableName}.{colName}");
                }
            }

            return sb.ToString();
        }

        // -------------------------------------------------------
        // Build join list from ALL known edges in JoinGraphService
        // (includes explicit registrations, FK constraints, inferred)
        // -------------------------------------------------------
        private string BuildJoinList(JoinGraphService joinGraph)
        {
            if (!joinGraph.Edges.Any())
                return "  (no join paths found — register joins manually in Program.cs)";

            var sb = new StringBuilder();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var e in joinGraph.Edges)
            {
                // Show both directions so LLM can pick the right BaseTable
                var line1 = $"  JOIN {e.ChildTable} ON {e.ChildTable}.{e.ChildColumn} = {e.ParentTable}.{e.ParentColumn}";
                var line2 = $"  JOIN {e.ParentTable} ON {e.ChildTable}.{e.ChildColumn} = {e.ParentTable}.{e.ParentColumn}";

                if (seen.Add(line1)) sb.AppendLine(line1);
                if (seen.Add(line2)) sb.AppendLine(line2);
            }

            return sb.ToString();
        }

        private string InferBaseTable(SchemaService schemaService, string question)
        {
            var q = question.ToLower();

            foreach (var tableName in schemaService.TableChunks.Keys)
                if (q.Contains(tableName.ToLower()))
                    return tableName;

            if (q.Contains("department"))
                return schemaService.TableChunks.Keys
                    .FirstOrDefault(t => t.Equals("Department", StringComparison.OrdinalIgnoreCase))
                    ?? schemaService.TableChunks.Keys.First();

            return schemaService.TableChunks.Keys.First();
        }

        // -------------------------------------------------------
        // Core JSON-mode LLM call
        // -------------------------------------------------------
        public async Task<string> QueryPlanAsync(string prompt)
        {
            Console.WriteLine("====== LLM PROMPT START ======");
            Console.WriteLine(prompt);
            Console.WriteLine("====== LLM PROMPT END ======");

            var requestBody = new
            {
                model = "llama3.2:latest",
                prompt = prompt,
                stream = false,
                format = "json",
                options = new { temperature = 0, top_p = 0.9 }
            };

            var response = await _httpClient.PostAsync(
                "http://localhost:11434/api/generate",
                new StringContent(JsonSerializer.Serialize(requestBody), Encoding.UTF8, "application/json"));

            var json = await response.Content.ReadAsStringAsync();

            using var doc = JsonDocument.Parse(json);
            var raw = doc.RootElement.GetProperty("response").GetString();

            Console.WriteLine("====== RAW LLM OUTPUT ======");
            Console.WriteLine(raw);
            Console.WriteLine("============================");

            if (string.IsNullOrWhiteSpace(raw))
                return "INVALID_EMPTY_RESPONSE";

            return ExtractJson(raw);
        }

        public async Task<string> GenerateSqlAsync(string prompt)
        {
            var requestBody = new
            {
                model = "phi3:mini",
                prompt = prompt,
                stream = false,
                options = new { temperature = 0 }
            };

            var response = await _httpClient.PostAsync(
                "http://localhost:11434/api/generate",
                new StringContent(JsonSerializer.Serialize(requestBody), Encoding.UTF8, "application/json"));

            var json = await response.Content.ReadAsStringAsync();
            var result = JsonDocument.Parse(json);
            return CleanSql(result.RootElement.GetProperty("response").GetString());
        }

        public async Task<string> ReviewAndSimplifyAsync(string originalSql, string schema, string question)
        {
            return await GenerateSqlAsync($@"
You are a strict SQL validator. Output ONLY the corrected SQL query. No explanations. No markdown.

Schema: {schema}
Question: {question}
Original SQL: {originalSql}
");
        }

        private string ExtractJson(string raw)
        {
            raw = raw.Trim();
            if (!raw.StartsWith("{") && raw.Contains("{")) raw = raw[raw.IndexOf("{")..];
            if (!raw.EndsWith("}") && raw.Contains("}")) raw = raw[..(raw.LastIndexOf("}") + 1)];
            if (!raw.StartsWith("{")) raw = "{" + raw;
            if (!raw.EndsWith("}")) raw = raw + "}";
            return raw;
        }

        private string CleanSql(string? sql)
        {
            if (string.IsNullOrWhiteSpace(sql)) return string.Empty;
            sql = sql.Trim()
                     .Replace("```sql", "", StringComparison.OrdinalIgnoreCase)
                     .Replace("```", "").Trim();
            sql = Regex.Replace(sql, @"\s+", " ").Trim();
            var idx = sql.IndexOf("SELECT", StringComparison.OrdinalIgnoreCase);
            if (idx > 0) sql = sql[idx..];
            return sql.Trim();
        }
    }
}