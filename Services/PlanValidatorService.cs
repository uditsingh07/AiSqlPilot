using AiSqlPilot.Models;

namespace AiSqlPilot.Services
{
    public class PlanValidatorService
    {
        public bool Validate(QueryPlan plan)
        {
            if (plan == null)
                return false;

            if (string.IsNullOrWhiteSpace(plan.BaseTable))
                return false;

            // Validate Select columns
            foreach (var col in plan.Select)
            {
                if (string.IsNullOrWhiteSpace(col))
                    return false;

                // Must be fully qualified
                if (!col.Contains("."))
                    return false;

                // No SQL expressions allowed
                if (col.Contains("(") || col.Contains(")"))
                    return false;
            }

            // Validate Aggregations
            foreach (var agg in plan.Aggregations)
            {
                if (string.IsNullOrWhiteSpace(agg.Type) ||
                    string.IsNullOrWhiteSpace(agg.Column) ||
                    string.IsNullOrWhiteSpace(agg.Alias))
                    return false;

                if (!agg.Column.Contains("."))
                    return false;
            }

            // If aggregations exist, GroupBy must include all Select columns
            if (plan.Aggregations.Any())
            {
                foreach (var col in plan.Select)
                {
                    if (!plan.GroupBy.Contains(col))
                        plan.GroupBy.Add(col);
                }
            }

            return true;
        }
    }
}