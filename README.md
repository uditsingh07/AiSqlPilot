# AiSqlPilot 🤖

> A natural language to SQL engine powered by a local LLM. Ask questions in plain English and get real SQL query results from your SQL Server database — no cloud APIs, no data leaving your machine.

---

## What It Does

Type a question like:

> *"List each department's name along with the total number of employees and average salary"*

And get back:

```json
{
  "status": "VALID",
  "generatedSql": "SELECT Department.Department_Name, COUNT(Employee.ID) AS Total_Employees, AVG(Employee.Salary) AS Average_Salary FROM Department LEFT JOIN Employee ON Employee.Fk_Department_Id = Department.Department_Id GROUP BY Department.Department_Id, Department.Department_Name",
  "results": [...]
}
```

Everything runs **locally** — your database, your LLM, your data.

---

## Architecture

```
User Question
      │
      ▼
┌─────────────────┐
│  Embedding      │  Converts question to a vector (nomic-embed-text)
│  Service        │
└────────┬────────┘
         │
         ▼
┌─────────────────┐
│  Vector Store   │  Finds the most relevant table schemas
│  Service        │  using cosine similarity
└────────┬────────┘
         │
         ▼
┌─────────────────┐
│  LLM Service    │  Sends schema + question to llama3.2
│                 │  Gets back a structured JSON query plan
└────────┬────────┘
         │
         ▼
┌─────────────────┐
│  Plan           │  Normalizes the LLM output:
│  Normalization  │  - Qualifies unqualified columns
│  Service        │  - Moves aggregations out of SELECT
│                 │  - Fixes GROUP BY
│                 │  - Strips subqueries
└────────┬────────┘
         │
         ▼
┌─────────────────┐
│  Plan           │  Validates the plan structure before
│  Validator      │  building SQL — catches bad LLM output early
└────────┬────────┘
         │
         ▼
┌─────────────────┐
│  Join Graph     │  Resolves correct JOIN paths from real
│  Service        │  FK metadata — replaces hallucinated joins
└────────┬────────┘
         │
         ▼
┌─────────────────┐
│  SQL Builder    │  Deterministic code builds the final SQL
│  Service        │  from the validated plan
└────────┬────────┘
         │
         ▼
┌─────────────────┐
│  SQL Safety     │  Blocks DELETE, DROP, UPDATE, INSERT —
│  Service        │  only SELECT queries are allowed
└────────┬────────┘
         │
         ▼
┌─────────────────┐
│  Database       │  Validates SQL syntax against real DB
│  Service        │  inside a rolled-back transaction
└────────┬────────┘
         │
         ▼
      Results
```

---

## Tech Stack

| Component | Technology |
|---|---|
| Backend | ASP.NET Core (.NET 8) Minimal API |
| Database | SQL Server |
| LLM | llama3.2 via Ollama (local) |
| Embeddings | nomic-embed-text via Ollama (local) |
| Query execution | Dapper |
| SQL connectivity | Microsoft.Data.SqlClient |

---

## Prerequisites

### 1. Ollama (local LLM runtime)

Download and install from [ollama.com](https://ollama.com)

Then pull the required models:

```bash
ollama pull llama3.2
ollama pull nomic-embed-text
```

Verify they're running:

```bash
ollama list
```

### 2. SQL Server

Any edition works (Developer, Express, LocalDB).

### 3. .NET 8 SDK

Download from [dotnet.microsoft.com](https://dotnet.microsoft.com/download)

---

## Getting Started

### 1. Clone the repository

```bash
git clone https://github.com/yourusername/AiSqlPilot.git
cd AiSqlPilot
```

### 2. Configure the database connection

Open `appsettings.json` and update the connection string:

```json
{
  "ConnectionStrings": {
    "DefaultConnection": "Server=YOUR_SERVER;Database=YOUR_DB;Trusted_Connection=True;TrustServerCertificate=True;"
  }
}
```

### 3. Run the application

```bash
dotnet run
```

The API will start at `https://localhost:5001`.

On startup you'll see the schema and join graph printed to console — verify your tables and relationships are detected correctly.

### 4. Ask a question

```bash
curl -X POST "https://localhost:5001/api/query?question=List all employees with their department name" \
     -H "Content-Type: application/json"
```

Or use any HTTP client (Postman, Bruno, etc.).

---

## API

### `POST /api/query`

**Query parameter:** `question` (string) — your natural language question

**Response:**

```json
{
  "status": "VALID",
  "generatedSql": "SELECT ...",
  "lastError": null
}
```

**Status values:**

| Status | Meaning |
|---|---|
| `VALID` | SQL was generated and validated successfully |
| `INVALID_QUERY` | SQL was generated but failed DB validation — see `lastError` |
| `INVALID_PLAN_STRUCTURE` | LLM produced a plan that failed structural validation |
| `PLAN_PARSE_FAILED` | LLM response could not be parsed as JSON |
| `UNSAFE_SQL` | Generated SQL contained dangerous keywords (DELETE, DROP, etc.) |
| `TABLE_NOT_FOUND` | No relevant tables found for the question |
| `SQL_BUILD_FAILED` | Plan was valid but SQL could not be constructed |

---

## Services Explained

### `SchemaService`
Loads the complete database schema at startup — every table, every column with data types, and all foreign key relationships. Also infers join relationships from column naming conventions (e.g. `FK_EmpID` → `Employee.ID`) for databases without FK constraints defined.

### `EmbeddingService`
Converts text to vector embeddings using `nomic-embed-text` running in Ollama. Used to find semantically similar table schemas.

### `VectorStoreService`
In-memory vector store. Stores one embedding per table schema chunk. At query time, finds the most relevant tables using cosine similarity plus keyword boosting. Includes bridge table detection — if two retrieved tables are only connected through a third table, that third table is automatically included.

### `LlmService`
Calls `llama3.2` via Ollama. Sends the question, the exact column names from the real schema, and the valid join paths. Returns a structured JSON query plan. The prompt explicitly lists every valid column name to prevent hallucination.

### `PlanNormalizationService`
Cleans up LLM output before it reaches the validator:
- Moves aggregation functions from `Select` to `Aggregations`
- Converts subqueries in Select to proper aggregations
- Qualifies unqualified column names (e.g. `Department_Name` → `Department.Department_Name`)
- Clears `GroupBy` when there are no aggregations
- Normalizes join type strings (`INNER JOIN` → `INNER`)

### `PlanValidatorService`
Validates the normalized plan structure — checks that all columns are qualified, aggregations are well-formed, and GroupBy is consistent with Select.

### `JoinGraphService`
Resolves correct JOIN paths using the FK relationships detected by SchemaService. Uses BFS (breadth-first search) from the BaseTable to find join paths of any depth. Prioritizes FK-constraint and FK_-prefix edges over inferred shared-column edges. Discards all LLM-generated join column names (which are often hallucinated) and replaces them with real column names.

### `SqlBuilderService`
Deterministic SQL builder. Takes the validated plan and constructs T-SQL. Handles SELECT, FROM, JOIN, WHERE, GROUP BY, HAVING, ORDER BY. No LLM involved — pure code, predictable output.

### `SqlSafetyService`
Blocks any SQL that isn't a pure SELECT. Rejects queries containing `DELETE`, `UPDATE`, `INSERT`, `DROP`, `TRUNCATE`, `ALTER`, `EXEC`, `MERGE`, `CREATE`, or multiple statements (`;`).

### `DatabaseService`
Validates generated SQL against the real database by executing it inside a rolled-back transaction. This catches column name errors, ambiguous references, and syntax issues without modifying any data. Returns the exact SQL Server error message when validation fails.

---

## Example Questions

**Simple — single table:**
- `List all employees with their first name and salary`
- `Show all department names`
- `Find all female employees`

**Medium — two tables:**
- `Show each employee's full name and their department name`
- `Count how many employees are in each department`
- `Which department has the most employees?`

**Complex — three tables:**
- `List each department with total employees, average salary, and highest salary ever recorded`
- `Show each employee's name and how many times their salary has changed`
- `List all employees with their department name and complete salary history`

---

## Known Limitations

- **Local LLM accuracy** — `llama3.2` is a 2B parameter model. It follows instructions well for straightforward queries but may struggle with very complex multi-step questions. Larger models (llama3.1:70b, etc.) will produce better results.
- **No WHERE clause support** — filtering by specific values (e.g. `WHERE salary > 50000`) is not yet implemented in the query plan model.
- **Single database** — the system connects to one database at startup. Multi-database queries are not supported.
- **4-table schema** — the current vector retrieval is tuned for a small schema. A 100-table version with reasoning-based retrieval is in development.

---

## What I Learned Building This

This project taught me several hard lessons about building LLM-powered applications:

**1. Small LLMs hallucinate column names.** `llama3.2` would invent column names like `Department.Name` when the real column was `Department.Department_Name`. Fix: inject the exact column list into every prompt so the model has no room to guess.

**2. Vector retrieval drops critical tables.** Cosine similarity on table names doesn't understand JOIN relationships. `Employee` kept getting dropped even though it was required to bridge `Department` and `employeehistory`. Fix: bridge table detection — if a table connects two already-selected tables, always include it.

**3. LLM output needs a normalization layer.** Even with a good prompt, the model would put aggregation functions inside `SELECT`, add unnecessary `GROUP BY` clauses, or generate subqueries instead of simple `MAX()`. Fix: a dedicated normalization service that cleans the output before it reaches the SQL builder.

**4. Validate SQL before returning it.** Executing SQL inside a rolled-back transaction is a cheap way to catch column name errors before they reach the user. The `lastError` field in the response tells you exactly what SQL Server rejected.

**5. Deterministic SQL building beats LLM SQL generation.** Having the LLM produce a structured JSON plan — and then building SQL from that plan with normal C# code — is far more reliable than asking the LLM to write SQL directly.

---

## Roadmap

- [ ] WHERE clause support (filter conditions)
- [ ] ORDER BY support from natural language ("sort by highest salary")
- [ ] Query result execution and return (currently only validates)
- [ ] 100-table version with reasoning-based retrieval
- [ ] Query history and caching
- [ ] Support for larger Ollama models

---

## License

MIT

---

## Author

Built as a learning project exploring local LLM integration with SQL Server for natural language database querying.
