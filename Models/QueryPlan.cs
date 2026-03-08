namespace AiSqlPilot.Models
{
    public class QueryPlan
    {
        public string BaseTable { get; set; }

        public List<JoinPlan> Joins { get; set; } = new();

        public List<string> Select { get; set; } = new();

        public List<AggregationPlan> Aggregations { get; set; } = new();

        public List<string> GroupBy { get; set; } = new();

        public List<HavingPlan> Having { get; set; } = new();

        public List<OrderByPlan> OrderBy { get; set; } = new();
    }

    public class JoinPlan
    {
        public string Table { get; set; }

        public string LeftColumn { get; set; }

        public string RightColumn { get; set; }

        public string Type { get; set; } = "LEFT";
    }

    public class AggregationPlan
    {
        public string Type { get; set; }

        public string Column { get; set; }

        public string Alias { get; set; }

        // NEW: allow complex expressions
        public string Expression { get; set; }
        public bool IsDistinct { get; internal set; }
    }

    public class HavingPlan
    {
        public string Column { get; set; }

        public string Operator { get; set; }

        public string Value { get; set; }
    }

    public class OrderByPlan
    {
        public string Column { get; set; }

        public string Direction { get; set; } = "ASC";
    }
}