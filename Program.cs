using AiSqlPilot.Data;
using AiSqlPilot.Models;
using AiSqlPilot.Services;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);

// Add services
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.AddHttpClient<LlmService>();
builder.Services.AddScoped<SqlSafetyService>();
builder.Services.AddScoped<DatabaseService>();
builder.Services.AddSingleton<SchemaService>();
builder.Services.AddHttpClient();
builder.Services.AddHttpClient<EmbeddingService>();
builder.Services.AddSingleton<VectorStoreService>();
builder.Services.AddSingleton<SqlBuilderService>();
builder.Services.AddSingleton<PlanValidatorService>();
builder.Services.AddSingleton<PlanNormalizationService>();
builder.Services.AddSingleton<JoinGraphService>();
builder.Services.AddSingleton<SqlBuilderService>();
var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var schema = scope.ServiceProvider.GetRequiredService<SchemaService>();
    var embedding = scope.ServiceProvider.GetRequiredService<EmbeddingService>();
    var vectorStore = scope.ServiceProvider.GetRequiredService<VectorStoreService>();

    foreach (var table in schema.TableChunks)
    {
        var vector = embedding.GenerateEmbeddingAsync(table.Value).Result;

        vectorStore.Add(
            table.Key,
            table.Value,
            vector
        );
    }
}

// Swagger
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();

// Test endpoint
app.MapGet("/", () => "AI SQL Pilot Running 🚀");

app.MapGet("/test-search", async (
    string question,
    EmbeddingService embedding,
    VectorStoreService vectorStore) =>
{
    var queryVector = await embedding.GenerateEmbeddingAsync(question);

    var results = vectorStore.Search(queryVector, question, topK: 2);

    return Results.Ok(results.Select(r => new
    {
        r.TableName
    }));
});

//Test Embedding
app.MapGet("/test-embedding", async (EmbeddingService embedding) =>
{
    var vector = await embedding.GenerateEmbeddingAsync("Employee salary");

    return Results.Ok(new
    {
        length = vector.Length,
        firstValue = vector[0]
    });
});

// AI Query Endpoint
app.MapPost("/api/query/v1", async (
    string question,
    LlmService llm,
    SqlSafetyService safety,
    DatabaseService database,
    EmbeddingService embedding,
    VectorStoreService vectorStore
) =>
{
    // 🔹 STEP 1: Embed the user question
    var queryVector = await embedding.GenerateEmbeddingAsync(question);

    // 🔹 STEP 2: Retrieve relevant tables
    var relevantTables = vectorStore.Search(queryVector, question, topK: 2);

    // If nothing retrieved, fail fast
    if (!relevantTables.Any())
    {
        return Results.Ok(new
        {
            generatedSql = "TABLE_NOT_FOUND",
            status = "NO_RELEVANT_TABLES"
        });
    }

    // 🔹 STEP 3: Build dynamic schema
    var dynamicSchema = string.Join("\n\n",
        relevantTables.Select(t => t.Content));

    // 🔹 STEP 4: Build strict prompt
    string prompt = $@"
You are a strict Microsoft SQL Server query generator.

You MUST follow this decision process:

STEP 1:
Check whether all tables required to answer the question exist in the provided Database Schema.

STEP 2:
- If ANY required table does NOT exist in the schema,
  output exactly:
  TABLE_NOT_FOUND
- If all required tables exist,
  output ONLY a single valid SQL Server SELECT query.

STRICT OUTPUT RULES:
- Output must be either:
  1) A single SELECT query
  OR
  2) TABLE_NOT_FOUND
- Do NOT output both.
- Do NOT explain anything.
- Do NOT add comments.
- Do NOT wrap output in markdown.
- Do NOT invent tables.
- Use ONLY tables and columns from the provided schema.
- Only SELECT queries are allowed.
- Use TOP only if explicitly requested in the question.
- Always declare and use proper table aliases.
- Ensure all referenced aliases are defined.

MINIMAL TABLE RULE:
- If the question can be fully answered using a single table,
  DO NOT use JOIN.
- Only use JOIN if required columns exist in different tables.
- Prefer the simplest valid query.

AGGREGATION RULE:
- When counting related records, use GROUP BY unless a window function is explicitly required.
- Do NOT reference columns that do not exist in the provided schema.
- All aliases must be declared before use.

DYNAMIC COLUMN RULE:
- If the question requests dynamic columns, use appropriate SQL Server functions such as STRING_AGG.
- Do NOT invent aliases.

Database Schema (Relevant Tables Only):
{dynamicSchema}

User Question:
{question}
";

    // 🔹 STEP 5: Generate SQL
    var sql = await llm.GenerateSqlAsync(prompt);

    sql = await llm.ReviewAndSimplifyAsync(sql, dynamicSchema, question);
    // 🔹 STEP 6: Safety check
    if (!safety.IsSafe(sql))
        return Results.BadRequest("Generated SQL is not safe.");

    // 🔹 STEP 7: Validate against DB
    var (isValid, lastError) = await database.ValidateQueryAsync(sql);

    if (!isValid)
    {
        return Results.Ok(new
        {
            status = "INVALID_QUERY",
            generatedSql = sql,
            lastError
        });
    }

    return Results.Ok(new
    {
        generatedSql = sql,
        status = "VALID"
    });
});
var joinGraph = app.Services.GetRequiredService<JoinGraphService>();
joinGraph
    .RegisterJoin("Employee", "Fk_Department_Id", "Department", "Department_Id")
    .RegisterJoin("employeehistory", "FK_EmpID", "Employee", "ID")
    .RegisterJoin("employeehistory", "Fk_Department_Id", "Department", "Department_Id");

app.MapPost("/api/query", async (
    string question,
    LlmService llm,
    EmbeddingService embedding,
    VectorStoreService vectorStore,
    SqlBuilderService sqlBuilder,
    PlanValidatorService planValidator,
    DatabaseService database,
    SqlSafetyService safety,
    PlanNormalizationService normalizer,
    SchemaService schemaService,
    JoinGraphService joinGraph
) =>
{
    if (string.IsNullOrWhiteSpace(question))
        return Results.BadRequest("Question cannot be empty.");

    // STEP 1: Embedding
    var queryVector = await embedding.GenerateEmbeddingAsync(question);

    // STEP 2: Relevant schema chunks
    var relevantTables = vectorStore.Search(queryVector, question, topK: 5);
    if (!relevantTables.Any())
        return Results.Ok(new { status = "TABLE_NOT_FOUND", generatedSql = string.Empty });

    var dynamicSchema = string.Join("\n\n", relevantTables.Select(t => t.Content));

    // STEP 3: Generate plan — inject exact columns + join paths into prompt
    var planJson = await llm.GenerateQueryPlanAsync(question, dynamicSchema, schemaService, joinGraph);

    if (string.IsNullOrWhiteSpace(planJson))
        return Results.Ok(new { status = "EMPTY_PLAN_RESPONSE", rawPlan = planJson });

    if (planJson.Trim() == "TABLE_NOT_FOUND")
        return Results.Ok(new { status = "TABLE_NOT_FOUND", generatedSql = string.Empty });

    // STEP 4: Deserialize
    QueryPlan plan;
    try
    {
        plan = JsonSerializer.Deserialize<QueryPlan>(
            planJson,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
    }
    catch
    {
        return Results.Ok(new { status = "PLAN_PARSE_FAILED", rawPlan = planJson });
    }

    if (plan == null)
        return Results.Ok(new { status = "PLAN_DESERIALIZED_NULL", rawPlan = planJson });

    // STEP 5: Normalize (qualify unqualified columns, fix join types, sync GroupBy)
    plan = normalizer.Normalize(plan);

    // STEP 6: Validate
    if (!planValidator.Validate(plan))
        return Results.Ok(new { status = "INVALID_PLAN_STRUCTURE", rawPlan = planJson });

    // STEP 7: Build SQL (EnsureRequiredJoins runs here, rebuilds joins from graph)
    var sql = sqlBuilder.Build(plan);
    if (string.IsNullOrWhiteSpace(sql))
        return Results.Ok(new { status = "SQL_BUILD_FAILED", rawPlan = planJson });

    // STEP 8: Safety check
    if (!safety.IsSafe(sql))
        return Results.BadRequest(new { status = "UNSAFE_SQL", generatedSql = sql });

    // STEP 9: Validate against DB
    var (isValid, lastError) = await database.ValidateQueryAsync(sql);

    return Results.Ok(new
    {
        status = isValid ? "VALID" : "INVALID_QUERY",
        generatedSql = sql,
        lastError
    });
});
app.Run();