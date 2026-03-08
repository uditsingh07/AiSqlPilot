using AiSqlPilot.Models;
using Qdrant.Client;
using Qdrant.Client.Grpc;

namespace AiSqlPilot.Services
{
    public class VectorStoreServicev1
    {
        private readonly QdrantClient _client;
        private const string CollectionName = "schema_vectors";

        public VectorStoreServicev1()
        {
            // Qdrant default ports:
            // REST 6333
            // GRPC 6334
            _client = new QdrantClient(
                            host: "localhost",
                            port: 60730,
                            apiKey: "6uWsurJxg88zYc2J79CZA"
                        );
        }

        // -------------------------------------------------
        // Initialize collection
        // -------------------------------------------------
        public async Task InitializeAsync(int vectorSize)
        {
            var collections = await _client.ListCollectionsAsync();

            if (!collections.Contains(CollectionName))
            {
                await _client.CreateCollectionAsync(
                    CollectionName,
                    new VectorParams
                    {
                        Size = (ulong)vectorSize,
                        Distance = Distance.Cosine
                    });
            }
        }

        // -------------------------------------------------
        // Add embedding to Qdrant
        // -------------------------------------------------
        public async Task AddAsync(string tableName, string content, float[] embedding)
        {
            if (string.IsNullOrWhiteSpace(tableName) ||
                embedding == null ||
                embedding.Length == 0)
                return;

            var point = new PointStruct
            {
                Id = new PointId { Uuid = Guid.NewGuid().ToString() },
                Vectors = embedding,
                Payload =
                {
                    ["table"] = tableName.Trim(),
                    ["content"] = content ?? ""
                }
            };

            await _client.UpsertAsync(CollectionName, new[] { point });
        }

        // -------------------------------------------------
        // Search relevant schema
        // -------------------------------------------------
        public async Task<List<VectorRecord>> SearchAsync(
            float[] queryEmbedding,
            string question,
            int topK = 3,
            double minScore = 0.60)
        {
            question = question.ToLower();

            var questionWords = question
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Distinct()
                .ToList();

            // Qdrant vector search
            var results = await _client.SearchAsync(
                CollectionName,
                queryEmbedding,
                limit: 6 // fetch more then re-rank
            );

            var scored = new List<(VectorRecord Record, double Score)>();

            foreach (var r in results)
            {
                var table = r.Payload["table"].StringValue;
                var content = r.Payload["content"].StringValue;

                double similarity = r.Score; // already cosine similarity
                double boost = 0;

                var tableLower = table.ToLower();
                var contentLower = content.ToLower();

                // -----------------------------
                // Strong table name match
                // -----------------------------
                if (question.Contains(tableLower))
                    boost += 0.40;

                // -----------------------------
                // Column keyword boosting
                // -----------------------------
                foreach (var word in questionWords)
                {
                    if (word.Length < 3)
                        continue;

                    if (contentLower.Contains(word))
                        boost += 0.05;
                }

                // -----------------------------
                // Join table hint boosting
                // -----------------------------
                if (question.Contains("history") && tableLower.Contains("history"))
                    boost += 0.20;

                if (question.Contains("department") && tableLower.Contains("department"))
                    boost += 0.20;

                var record = new VectorRecord
                {
                    TableName = table,
                    Content = content,
                    Embedding = null
                };

                scored.Add((record, similarity + boost));
            }

            // -------------------------------------------------
            // Rank results
            // -------------------------------------------------
            var ranked = scored
                .OrderByDescending(x => x.Score)
                .ToList();

            // -------------------------------------------------
            // Apply threshold
            // -------------------------------------------------
            var filtered = ranked
                .Where(x => x.Score >= minScore)
                .Take(topK)
                .Select(x => x.Record)
                .ToList();

            // -------------------------------------------------
            // Fallback if empty
            // -------------------------------------------------
            if (!filtered.Any())
            {
                filtered = ranked
                    .Take(topK)
                    .Select(x => x.Record)
                    .ToList();
            }

            // -------------------------------------------------
            // Ensure join table included
            // -------------------------------------------------
            if (filtered.Count == 1 && ranked.Count > 1)
            {
                filtered.Add(ranked[1].Record);
            }

            return filtered;
        }
    }
}