using System.Text.RegularExpressions;

namespace AiSqlPilot.Services
{
    public class SqlSafetyService
    {
        private static readonly string[] BlockedKeywords =
        {
            "DELETE", "UPDATE", "INSERT",
            "DROP", "TRUNCATE", "ALTER",
            "EXEC", "MERGE", "CREATE"
        };

        public bool IsSafe(string sql)
        {
            if (string.IsNullOrWhiteSpace(sql))
                return false;

            sql = sql.Trim();

            // ❌ Block multiple statements
            if (sql.Contains(";"))
                return false;

            // ❌ Remove comments before checking
            sql = RemoveComments(sql);

            // ✅ Must start with SELECT only
            if (!Regex.IsMatch(sql, @"^\s*SELECT\b", RegexOptions.IgnoreCase))
                return false;

            // ❌ Block dangerous keywords anywhere
            foreach (var keyword in BlockedKeywords)
            {
                if (Regex.IsMatch(sql,
                    $@"\b{keyword}\b",
                    RegexOptions.IgnoreCase))
                {
                    return false;
                }
            }

            return true;
        }

        private string RemoveComments(string sql)
        {
            // Remove -- comments
            sql = Regex.Replace(sql, @"--.*?$",
                "", RegexOptions.Multiline);

            // Remove /* */ comments
            sql = Regex.Replace(sql,
                @"/\*.*?\*/",
                "",
                RegexOptions.Singleline);

            return sql;
        }
    }
}