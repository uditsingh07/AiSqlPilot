using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace AiSqlPilot.Services
{
    public class EmbeddingService
    {
        private readonly HttpClient _httpClient;

        private const string OllamaUrl = "http://localhost:11434/api/embeddings";
        private const string ModelName = "nomic-embed-text";

        public EmbeddingService(HttpClient httpClient)
        {
            _httpClient = httpClient;
        }

        public async Task<float[]> GenerateEmbeddingAsync(string text)
        {
            var requestBody = new
            {
                model = ModelName,
                prompt = text
            };

            var response = await _httpClient.PostAsync(
                OllamaUrl,
                new StringContent(
                    JsonSerializer.Serialize(requestBody),
                    Encoding.UTF8,
                    "application/json")
            );

            response.EnsureSuccessStatusCode();

            var json = await response.Content.ReadAsStringAsync();

            using var doc = JsonDocument.Parse(json);

            var embeddingArray = doc.RootElement
                .GetProperty("embedding")
                .EnumerateArray()
                .Select(x => x.GetSingle())
                .ToArray();

            return embeddingArray;
        }
    }
}