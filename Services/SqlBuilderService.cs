using System.Text;
using AiSqlPilot.Models;

namespace AiSqlPilot.Services
{
    public class SqlBuilderService
    {
        private readonly JoinGraphService _joinGraph;

        public SqlBuilderService(JoinGraphService joinGraph)
        {
            _joinGraph = joinGraph;
        }

        public string Build(QueryPlan plan)
        {
            if (plan == null)
                throw new ArgumentNullException(nameof(plan));

            if (string.IsNullOrWhiteSpace(plan.BaseTable))
                throw new InvalidOperationException("BaseTable is required.");

            if (!plan.Select.Any() && !plan.Aggregations.Any())
                throw new InvalidOperationException("SELECT cannot be empty.");

            // Ensure joins required by query
            _joinGraph.EnsureRequiredJoins(plan);

            var sb = new StringBuilder();
            var selectParts = new List<string>();
            var selectHash = new HashSet<string>();

            // -------------------------
            // SELECT COLUMNS
            // -------------------------
            foreach (var col in plan.Select)
            {
                if (string.IsNullOrWhiteSpace(col))
                    continue;

                var trimmed = col.Trim();

                if (!selectHash.Contains(trimmed))
                {
                    selectParts.Add(trimmed);
                    selectHash.Add(trimmed);
                }
            }

            // -------------------------
            // AGGREGATIONS
            // -------------------------
            foreach (var agg in plan.Aggregations)
            {
                if (agg == null)
                    continue;

                var alias = string.IsNullOrWhiteSpace(agg.Alias)
                    ? "AggValue"
                    : agg.Alias.Trim();

                string sql;

                // Expression support (CASE / formulas)
                if (!string.IsNullOrWhiteSpace(agg.Expression))
                {
                    sql = $"{agg.Expression.Trim()} AS {alias}";
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(agg.Type) ||
                        string.IsNullOrWhiteSpace(agg.Column))
                        continue;

                    var type = agg.Type.Trim().ToUpper();
                    var column = agg.Column.Trim();

                    if (type == "STRING_AGG")
                    {
                        // SQL Server does not support STRING_AGG(DISTINCT ...).
                        // Strip DISTINCT keyword if the LLM injects it — deduplication
                        // should be handled via GroupBy or a wrapping subquery instead.
                        var cleanColumn = System.Text.RegularExpressions.Regex
                            .Replace(column, @"(?i)^\s*DISTINCT\s+", string.Empty)
                            .Trim();

                        sql = $"STRING_AGG({cleanColumn}, ', ') AS {alias}";
                    }
                    else
                    {
                        sql = $"{type}({column}) AS {alias}";
                    }
                }

                if (!selectHash.Contains(sql))
                {
                    selectParts.Add(sql);
                    selectHash.Add(sql);
                }
            }

            // -------------------------
            // BUILD SELECT
            // -------------------------
            sb.Append("SELECT ");
            sb.Append(string.Join(", ", selectParts));

            // -------------------------
            // FROM
            // -------------------------
            sb.Append(" FROM ");
            sb.Append(plan.BaseTable.Trim());

            // -------------------------
            // JOINS (deduplicated)
            // -------------------------
            var seenJoins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var join in plan.Joins)
            {
                if (join == null)
                    continue;

                if (string.IsNullOrWhiteSpace(join.Table) ||
                    string.IsNullOrWhiteSpace(join.LeftColumn) ||
                    string.IsNullOrWhiteSpace(join.RightColumn))
                    continue;

                var joinKey = $"{join.Table}|{join.LeftColumn}|{join.RightColumn}";

                if (seenJoins.Contains(joinKey))
                    continue;

                seenJoins.Add(joinKey);

                var joinType = NormalizeJoinType(join.Type);

                sb.Append($" {joinType} JOIN {join.Table.Trim()}");
                sb.Append($" ON {join.LeftColumn.Trim()} = {join.RightColumn.Trim()}");
            }

            // -------------------------
            // GROUP BY
            // -------------------------
            if (plan.GroupBy.Any())
            {
                var validGroupBy = plan.GroupBy
                    .Where(g => !string.IsNullOrWhiteSpace(g))
                    .Select(g => g.Trim())
                    .Distinct()
                    .ToList();

                if (validGroupBy.Any())
                {
                    sb.Append(" GROUP BY ");
                    sb.Append(string.Join(", ", validGroupBy));
                }
            }

            // -------------------------
            // HAVING
            // -------------------------
            if (plan.Having != null && plan.Having.Any())
            {
                var havingParts = plan.Having
                    .Where(h =>
                        !string.IsNullOrWhiteSpace(h.Column) &&
                        !string.IsNullOrWhiteSpace(h.Operator) &&
                        !string.IsNullOrWhiteSpace(h.Value))
                    .Select(h =>
                        $"{h.Column.Trim()} {h.Operator.Trim()} {h.Value.Trim()}")
                    .ToList();

                if (havingParts.Any())
                {
                    sb.Append(" HAVING ");
                    sb.Append(string.Join(" AND ", havingParts));
                }
            }

            // -------------------------
            // ORDER BY
            // -------------------------
            if (plan.OrderBy != null && plan.OrderBy.Any())
            {
                var orderParts = plan.OrderBy
                    .Where(o => !string.IsNullOrWhiteSpace(o.Column))
                    .Select(o =>
                    {
                        var dir = string.IsNullOrWhiteSpace(o.Direction)
                            ? "ASC"
                            : o.Direction.Trim().ToUpper();

                        if (dir != "DESC")
                            dir = "ASC";

                        return $"{o.Column.Trim()} {dir}";
                    })
                    .ToList();

                if (orderParts.Any())
                {
                    sb.Append(" ORDER BY ");
                    sb.Append(string.Join(", ", orderParts));
                }
            }

            return sb.ToString();
        }

        private string NormalizeJoinType(string? type)
        {
            if (string.IsNullOrWhiteSpace(type))
                return "LEFT";

            var upper = type.Trim().ToUpper();

            return upper switch
            {
                "INNER" => "INNER",
                "LEFT" => "LEFT",
                "LEFT JOIN" => "LEFT",
                "INNER JOIN" => "INNER",
                _ => "LEFT"
            };
        }
    }
}