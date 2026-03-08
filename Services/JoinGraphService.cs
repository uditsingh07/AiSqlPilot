using AiSqlPilot.Models;
using AiSqlPilot.Services;

namespace AiSqlPilot.Services
{
    public class JoinGraphService
    {
        private readonly List<JoinEdge> _edges = new();

        public JoinGraphService(SchemaService schema)
        {
            // Edges are added in priority order — FindEdge returns the first match,
            // so higher-priority edges must be inserted first.

            // Priority 1: Real FK constraints
            foreach (var fk in schema.ForeignKeys.Where(f => f.Source == "fk-constraint"))
                AddEdgeIfNew(fk.ChildTable, fk.ChildColumn, fk.ParentTable, fk.ParentColumn, "fk-constraint");

            // Priority 2: FK_ prefix columns (most specific naming convention)
            foreach (var fk in schema.ForeignKeys.Where(f => f.Source == "inferred-fk-prefix"))
                AddEdgeIfNew(fk.ChildTable, fk.ChildColumn, fk.ParentTable, fk.ParentColumn, "inferred-fk-prefix");

            // Priority 3: Name-matched columns (e.g. Department_Id → Department)
            foreach (var fk in schema.ForeignKeys.Where(f => f.Source == "inferred-name"))
                AddEdgeIfNew(fk.ChildTable, fk.ChildColumn, fk.ParentTable, fk.ParentColumn, "inferred-name");

            Console.WriteLine("====== JOIN GRAPH EDGES ======");
            foreach (var e in _edges)
                Console.WriteLine($"  [{e.Source}] {e.ChildTable}.{e.ChildColumn} = {e.ParentTable}.{e.ParentColumn}");
            if (!_edges.Any())
                Console.WriteLine("  *** NO EDGES FOUND — add RegisterJoin() calls in Program.cs ***");
            Console.WriteLine("==============================");
        }

        // -------------------------------------------------------
        // Manual fallback — call from Program.cs if inference misses joins
        // Returns 'this' for fluent chaining:
        //   joinGraph.RegisterJoin(...).RegisterJoin(...)
        // -------------------------------------------------------
        public JoinGraphService RegisterJoin(
            string childTable, string childColumn,
            string parentTable, string parentColumn)
        {
            // Manual registrations go to the FRONT — highest priority
            _edges.Insert(0, new JoinEdge
            {
                ChildTable = childTable,
                ChildColumn = childColumn,
                ParentTable = parentTable,
                ParentColumn = parentColumn,
                Source = "explicit"
            });
            Console.WriteLine($"[JoinGraphService] Registered: {childTable}.{childColumn} = {parentTable}.{parentColumn}");
            return this;
        }

        public IReadOnlyList<JoinEdge> Edges => _edges.AsReadOnly();

        // -------------------------------------------------------
        // Called by SqlBuilderService.
        // Discards LLM joins, rebuilds from trusted edges via BFS.
        // -------------------------------------------------------
        public void EnsureRequiredJoins(QueryPlan plan)
        {
            var requiredTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var col in plan.Select)
            {
                var t = ExtractTable(col);
                if (!string.IsNullOrEmpty(t)) requiredTables.Add(t);
            }
            foreach (var agg in plan.Aggregations)
            {
                var t = ExtractTable(agg.Column);
                if (!string.IsNullOrEmpty(t)) requiredTables.Add(t);
            }

            requiredTables.Remove(plan.BaseTable);
            plan.Joins.Clear();

            if (!requiredTables.Any()) return;

            Console.WriteLine($"[JoinGraphService] BaseTable={plan.BaseTable}, Need=[{string.Join(", ", requiredTables)}]");

            var reachable = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { plan.BaseTable };
            var pending = new HashSet<string>(requiredTables, StringComparer.OrdinalIgnoreCase);

            for (int pass = 0; pass < pending.Count + 2 && pending.Any(); pass++)
            {
                var resolved = new List<string>();

                foreach (var target in pending.ToList())
                {
                    var edge = FindEdge(target, reachable);
                    if (edge == null) continue;

                    // Build the JOIN — always joining 'target' table
                    var join = edge.ChildTable.Equals(target, StringComparison.OrdinalIgnoreCase)
                        ? new JoinPlan
                        {
                            Table = edge.ChildTable,
                            LeftColumn = $"{edge.ChildTable}.{edge.ChildColumn}",
                            RightColumn = $"{edge.ParentTable}.{edge.ParentColumn}",
                            Type = "LEFT"
                        }
                        : new JoinPlan
                        {
                            Table = edge.ParentTable,
                            LeftColumn = $"{edge.ChildTable}.{edge.ChildColumn}",
                            RightColumn = $"{edge.ParentTable}.{edge.ParentColumn}",
                            Type = "LEFT"
                        };

                    plan.Joins.Add(join);
                    reachable.Add(target);
                    resolved.Add(target);
                    Console.WriteLine($"[JoinGraphService] Added: LEFT JOIN {join.Table} ON {join.LeftColumn} = {join.RightColumn}");
                }

                foreach (var r in resolved) pending.Remove(r);
            }

            foreach (var u in pending)
                Console.WriteLine($"[JoinGraphService] WARNING: No join path for '{u}' from '{plan.BaseTable}'");
        }

        // -------------------------------------------------------
        // Find the best edge connecting 'target' to any reachable table.
        //
        // "Best" = highest priority source, where priority is determined
        // by insertion order (explicit > fk-constraint > inferred-fk-prefix > inferred-name).
        //
        // Additionally, prefer edges where the FK_ column is the more
        // specific join path — avoids using a shared _Id column when
        // a dedicated FK_ column exists for the same table pair.
        // -------------------------------------------------------
        private JoinEdge? FindEdge(string target, HashSet<string> reachable)
        {
            // First pass: prefer FK_ or explicit edges
            foreach (var edge in _edges)
            {
                if (!IsSpecificEdge(edge)) continue;

                bool targetIsChild = edge.ChildTable.Equals(target, StringComparison.OrdinalIgnoreCase);
                bool targetIsParent = edge.ParentTable.Equals(target, StringComparison.OrdinalIgnoreCase);
                bool childReachable = reachable.Contains(edge.ChildTable);
                bool parentReachable = reachable.Contains(edge.ParentTable);

                if (targetIsChild && parentReachable) return edge;
                if (targetIsParent && childReachable) return edge;
            }

            // Second pass: any edge
            foreach (var edge in _edges)
            {
                bool targetIsChild = edge.ChildTable.Equals(target, StringComparison.OrdinalIgnoreCase);
                bool targetIsParent = edge.ParentTable.Equals(target, StringComparison.OrdinalIgnoreCase);
                bool childReachable = reachable.Contains(edge.ChildTable);
                bool parentReachable = reachable.Contains(edge.ParentTable);

                if (targetIsChild && parentReachable) return edge;
                if (targetIsParent && childReachable) return edge;
            }

            return null;
        }

        // Specific = explicit registration or FK_ prefix column
        private bool IsSpecificEdge(JoinEdge e) =>
            e.Source == "explicit" ||
            e.Source == "fk-constraint" ||
            e.Source == "inferred-fk-prefix" ||
            e.ChildColumn.StartsWith("FK_", StringComparison.OrdinalIgnoreCase);

        private void AddEdgeIfNew(string ct, string cc, string pt, string pc, string source)
        {
            bool exists = _edges.Any(e =>
                e.ChildTable.Equals(ct, StringComparison.OrdinalIgnoreCase) &&
                e.ChildColumn.Equals(cc, StringComparison.OrdinalIgnoreCase) &&
                e.ParentTable.Equals(pt, StringComparison.OrdinalIgnoreCase) &&
                e.ParentColumn.Equals(pc, StringComparison.OrdinalIgnoreCase));

            if (!exists)
                _edges.Add(new JoinEdge { ChildTable = ct, ChildColumn = cc, ParentTable = pt, ParentColumn = pc, Source = source });
        }

        private string? ExtractTable(string? col) =>
            string.IsNullOrWhiteSpace(col) || !col.Contains('.') ? null : col.Split('.')[0];

        public class JoinEdge
        {
            public string ChildTable { get; init; } = "";
            public string ChildColumn { get; init; } = "";
            public string ParentTable { get; init; } = "";
            public string ParentColumn { get; init; } = "";
            public string Source { get; init; } = "";
        }
    }
}