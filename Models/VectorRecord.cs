namespace AiSqlPilot.Models
{
    public class VectorRecord
    {
        public string TableName { get; set; }
        public string Content { get; set; }
        public float[] Embedding { get; set; }
    }
}