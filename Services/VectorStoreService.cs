using AiSqlPilot.Models;

namespace AiSqlPilot.Services
{
    /// <summary>
    /// In-memory vector store for schema chunks.
    ///
    /// Key fix: Search now ensures that any table which bridges two
    /// selected tables (e.g. Employee bridging Department ↔ employeehistory)
    /// is always included in results, even if it scores below topK.
    /// Without this, the LLM never sees Employee's columns or FKs.
    /// </summary>
    public class VectorStoreService
    {
        private readonly List<VectorRecord> _records = new();

        // -------------------------------------------------------
        // Add embedding to memory
        // -------------------------------------------------------
        public void Add(string tableName, string content, float[] embedding)
        {
            if (string.IsNullOrWhiteSpace(tableName) ||
                embedding == null ||
                embedding.Length == 0)
                return;

            _records.Add(new VectorRecord
            {
                TableName = tableName.Trim(),
                Content = content ?? "",
                Embedding = embedding
            });
        }

        // -------------------------------------------------------
        // Search for relevant schema chunks.
        //
        // Returns topK results by score, but ALWAYS includes any
        // table whose chunk text references another selected table
        // (i.e. bridge tables that the LLM needs to understand joins).
        // -------------------------------------------------------
        public List<VectorRecord> Search(
            float[] queryEmbedding,
            string question,
            int topK = 5,             // increased default — schema is small, cost is negligible
            double minScore = 0.50)   // lowered threshold — Employee may score moderately
        {
            if (!_records.Any())
                return new List<VectorRecord>();

            question = question.ToLower();

            var questionWords = question
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Distinct()
                .ToList();

            // Score every record
            var scored = _records
                .Select(r =>
                {
                    double similarity = CosineSimilarity(queryEmbedding, r.Embedding);
                    double boost = 0;

                    var tableLower = r.TableName.ToLower();
                    var contentLower = r.Content.ToLower();

                    // Strong boost for direct table name mention in question
                    if (question.Contains(tableLower))
                        boost += 0.40;

                    // Column keyword boosting
                    foreach (var word in questionWords)
                    {
                        if (word.Length < 3) continue;
                        if (contentLower.Contains(word))
                            boost += 0.05;
                    }

                    // Domain keyword boosting
                    if (question.Contains("history") && tableLower.Contains("history"))
                        boost += 0.20;

                    if (question.Contains("department") && tableLower.Contains("department"))
                        boost += 0.20;

                    if (question.Contains("employee") && tableLower.Contains("employee"))
                        boost += 0.20;

                    if (question.Contains("salary") && contentLower.Contains("salary"))
                        boost += 0.10;

                    return new { Record = r, Score = similarity + boost };
                })
                .OrderByDescending(x => x.Score)
                .ToList();

            // Apply threshold then take topK
            var filtered = scored
                .Where(x => x.Score >= minScore)
                .Take(topK)
                .Select(x => x.Record)
                .ToList();

            // Fallback: if threshold filtered everything, take top results anyway
            if (!filtered.Any())
            {
                filtered = scored
                    .Take(topK)
                    .Select(x => x.Record)
                    .ToList();
            }

            // -------------------------------------------------------
            // Bridge table guarantee:
            // If result set contains tables A and B, and there exists
            // a table C whose chunk mentions both A and B (meaning C
            // has FKs to both), include C even if it didn't rank in topK.
            //
            // Example: Department + employeehistory selected, but Employee
            // is missing. Employee chunk mentions both → include it.
            // -------------------------------------------------------
            var includedNames = filtered
                .Select(r => r.TableName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var notIncluded = _records
                .Where(r => !includedNames.Contains(r.TableName))
                .ToList();

            foreach (var candidate in notIncluded)
            {
                var contentLower = candidate.Content.ToLower();
                int matchCount = includedNames.Count(name =>
                    contentLower.Contains(name.ToLower()));

                // If this table's chunk references 2+ already-selected tables,
                // it's a bridge table — always include it
                if (matchCount >= 2)
                {
                    filtered.Add(candidate);
                    Console.WriteLine($"[VectorStoreService] Bridge table included: {candidate.TableName}");
                }
            }

            return filtered;
        }

        // -------------------------------------------------------
        // Cosine similarity
        // -------------------------------------------------------
        private double CosineSimilarity(float[] a, float[] b)
        {
            double dot = 0, magA = 0, magB = 0;

            int len = Math.Min(a.Length, b.Length);
            for (int i = 0; i < len; i++)
            {
                dot += a[i] * b[i];
                magA += a[i] * a[i];
                magB += b[i] * b[i];
            }

            magA = Math.Sqrt(magA);
            magB = Math.Sqrt(magB);

            return (magA == 0 || magB == 0) ? 0 : dot / (magA * magB);
        }
    }
}