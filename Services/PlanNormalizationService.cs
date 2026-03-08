using System.Text.RegularExpressions;
using AiSqlPilot.Models;

public class PlanNormalizationService
{
    public QueryPlan Normalize(QueryPlan plan)
    {
        if (plan == null)
            throw new ArgumentNullException(nameof(plan));

        // Ensure lists exist
        plan.Select ??= new List<string>();
        plan.Aggregations ??= new List<AggregationPlan>();
        plan.GroupBy ??= new List<string>();
        plan.Joins ??= new List<JoinPlan>();

        var originalSelect = plan.Select.ToList();
        var cleanedSelect = new List<string>();

        var extractedAggKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // ----------------------------------
        // Move aggregations from SELECT
        // ----------------------------------
        foreach (var item in originalSelect)
        {
            if (IsAggregation(item))
            {
                var agg = ParseAggregation(item);

                if (agg != null)
                {
                    var key = $"{agg.Type}|{agg.Column}|{agg.Alias}";

                    if (!extractedAggKeys.Contains(key))
                    {
                        plan.Aggregations.Add(agg);
                        extractedAggKeys.Add(key);
                    }
                }
            }
            else
            {
                cleanedSelect.Add(item.Trim());
            }
        }

        plan.Select = cleanedSelect;

        // ----------------------------------
        // Normalize & Deduplicate Aggregations
        // ----------------------------------
        var dedupedAggs = new List<AggregationPlan>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var agg in plan.Aggregations)
        {
            if (string.IsNullOrWhiteSpace(agg.Type) ||
                string.IsNullOrWhiteSpace(agg.Column))
                continue;

            agg.Type = agg.Type.Trim().ToUpper();
            agg.Column = agg.Column.Trim();
            agg.Alias = string.IsNullOrWhiteSpace(agg.Alias)
                ? $"{agg.Type}_Value"
                : agg.Alias.Trim();

            var key = $"{agg.Type}|{agg.Column}|{agg.Alias}";

            if (!seen.Contains(key))
            {
                seen.Add(key);
                dedupedAggs.Add(agg);
            }
        }

        plan.Aggregations = dedupedAggs;

        // ----------------------------------
        // Normalize GROUP BY
        // ----------------------------------
        NormalizeGroupBy(plan);

        return plan;
    }

    // ----------------------------------
    // Detect Aggregation
    // ----------------------------------
    private bool IsAggregation(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return false;

        return Regex.IsMatch(input,
            @"\b(COUNT|SUM|AVG|MIN|MAX|STRING_AGG)\s*\(",
            RegexOptions.IgnoreCase);
    }

    // ----------------------------------
    // Parse Aggregation Expression
    // ----------------------------------
    private AggregationPlan? ParseAggregation(string input)
    {
        var match = Regex.Match(input,
            @"^(?<func>\w+)\s*\((?<inside>.*)\)\s*(?:AS\s+(?<alias>\w+))?$",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        if (!match.Success)
            return null;

        var func = match.Groups["func"].Value.ToUpper();
        var inside = match.Groups["inside"].Value;
        var alias = match.Groups["alias"].Success
            ? match.Groups["alias"].Value
            : null;

        var isDistinct = Regex.IsMatch(inside, @"\bDISTINCT\b", RegexOptions.IgnoreCase);

        // Try to extract table.column
        var colMatch = Regex.Match(inside,
            @"[A-Za-z_]\w*\.[A-Za-z_]\w*",
            RegexOptions.IgnoreCase);

        string column;

        if (colMatch.Success)
        {
            column = colMatch.Value;
        }
        else
        {
            var firstArg = inside.Split(',')[0];
            firstArg = Regex.Replace(firstArg, @"\bDISTINCT\b", "", RegexOptions.IgnoreCase);
            column = firstArg.Trim();
        }

        if (string.IsNullOrWhiteSpace(alias))
        {
            var colName = column.Contains(".")
                ? column.Split('.').Last()
                : column;

            alias = $"{func}_{colName}";
        }

        return new AggregationPlan
        {
            Type = func,
            Column = column,
            Alias = alias,
            IsDistinct = isDistinct
        };
    }

    // ----------------------------------
    // Ensure proper GROUP BY
    // ----------------------------------
    private void NormalizeGroupBy(QueryPlan plan)
    {
        if (!plan.Aggregations.Any())
        {
            // No aggregations = no GROUP BY needed.
            // Clear anything the LLM incorrectly added.
            plan.GroupBy.Clear();
            return;
        }

        var groupSet = new HashSet<string>(
            plan.GroupBy.Where(g => !string.IsNullOrWhiteSpace(g))
                        .Select(g => g.Trim()),
            StringComparer.OrdinalIgnoreCase);

        foreach (var col in plan.Select)
        {
            if (!groupSet.Contains(col))
                groupSet.Add(col);
        }

        plan.GroupBy = groupSet.ToList();
    }
}