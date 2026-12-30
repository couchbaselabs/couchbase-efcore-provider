using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Net.WebSockets;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Text;
using Couchbase.EntityFrameworkCore.Extensions;
using Couchbase.EntityFrameworkCore.Infrastructure;
using Couchbase.EntityFrameworkCore.Metadata;
using Couchbase.EntityFrameworkCore.Query.Internal.Translators;
using Couchbase.EntityFrameworkCore.Storage.Internal;
using Couchbase.EntityFrameworkCore.Utils;
using Couchbase.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Storage.Internal;
using Microsoft.Extensions.Primitives;

namespace Couchbase.EntityFrameworkCore.Query.Internal;

public class CouchbaseQuerySqlGenerator : QuerySqlGenerator
{
    private readonly ConcurrentDictionary<string, CouchbaseKeyspace> _tableNameCache = new();

    // Set by VisitScalarSubquery for the SELECT it is about to render, and cleared by that
    // SELECT, so a scalar subquery projects its bare value (SELECT RAW) and nested SELECTs do not.
    private bool _rawProjectionForNextSelect;

    public CouchbaseQuerySqlGenerator(QuerySqlGeneratorDependencies dependencies) : base(dependencies)
    {
    }

    /// <inheritdoc />
    protected override Expression VisitCrossJoin(CrossJoinExpression crossJoinExpression)
    {
        return base.VisitCrossJoin(crossJoinExpression);
    }

    /// <summary>
    /// A join to a JSON collection of the same document (EF's CROSS APPLY, as in
    /// <c>SelectMany</c>) is an UNNEST in SQL++.
    /// </summary>
    protected override Expression VisitCrossApply(CrossApplyExpression crossApplyExpression)
    {
        switch (crossApplyExpression.Table)
        {
            case CouchbaseJsonArrayExpression jsonArray:
                Sql.Append("UNNEST ");
                GenerateJsonArray(jsonArray);
                return crossApplyExpression;

            // A query over the collection (filtered, ordered or paged): UNNEST the subquery's
            // result, which is computed per document.
            case SelectExpression { Tables: [CouchbaseJsonArrayExpression] } subquery:
                Sql.Append("UNNEST ");
                Visit(subquery);
                return crossApplyExpression;

            default:
                return base.VisitCrossApply(crossApplyExpression);
        }
    }

    /// <summary>
    /// A left join to a JSON collection of the same document (EF's OUTER APPLY, as when a query
    /// projects the collection) is a LEFT UNNEST in SQL++, which keeps a document whose collection
    /// is empty or missing.
    /// </summary>
    protected override Expression VisitOuterApply(OuterApplyExpression outerApplyExpression)
    {
        switch (outerApplyExpression.Table)
        {
            case CouchbaseJsonArrayExpression jsonArray:
                Sql.Append("LEFT UNNEST ");
                GenerateJsonArray(jsonArray);
                return outerApplyExpression;

            // A query over the collection (filtered, ordered or paged): UNNEST the subquery's
            // result, which is computed per document.
            case SelectExpression { Tables: [CouchbaseJsonArrayExpression] } subquery:
                Sql.Append("LEFT UNNEST ");
                Visit(subquery);
                return outerApplyExpression;

            default:
                return base.VisitOuterApply(outerApplyExpression);
        }
    }

    /// <inheritdoc />
    protected override Expression VisitSqlUnary(SqlUnaryExpression sqlUnaryExpression)
    {
        switch (sqlUnaryExpression.OperatorType)
        {
            case ExpressionType.Convert when sqlUnaryExpression.Type == typeof(decimal):
            case ExpressionType.Convert when sqlUnaryExpression.Type == typeof(float):
            case ExpressionType.Convert when sqlUnaryExpression.Type == typeof(float):
            case ExpressionType.Convert when sqlUnaryExpression.Type == typeof(uint):
            case ExpressionType.Convert when sqlUnaryExpression.Type == typeof(int):
            case ExpressionType.Convert when sqlUnaryExpression.Type == typeof(short):
            case ExpressionType.Convert when sqlUnaryExpression.Type == typeof(ushort):
            case ExpressionType.Convert when sqlUnaryExpression.Type == typeof(ulong):
            case ExpressionType.Convert when sqlUnaryExpression.Type == typeof(long):
            case ExpressionType.Convert when sqlUnaryExpression.Type == typeof(double):
            {
                Sql.Append("TONUMBER(");
                var requiresParentheses = RequiresParentheses(sqlUnaryExpression, sqlUnaryExpression.Operand);
                if (requiresParentheses)
                {
                    Sql.Append("(");
                }

                Visit(sqlUnaryExpression.Operand);
                if (requiresParentheses)
                {
                    Sql.Append(")");
                }

                Sql.Append(")");
                break;
            }

            case ExpressionType.Convert when sqlUnaryExpression.Type == typeof(string):
            {
                Sql.Append("TOSTRING(");
                var requiresParentheses = RequiresParentheses(sqlUnaryExpression, sqlUnaryExpression.Operand);
                if (requiresParentheses)
                {
                    Sql.Append("(");
                }

                Visit(sqlUnaryExpression.Operand);
                if (requiresParentheses)
                {
                    Sql.Append(")");
                }

                Sql.Append(")");
                break;
            }

            case ExpressionType.Convert
                when sqlUnaryExpression.Type == typeof(bool):
            {
                Sql.Append("TOBOOLEAN(");
                var requiresParentheses = RequiresParentheses(sqlUnaryExpression, sqlUnaryExpression.Operand);
                if (requiresParentheses)
                {
                    Sql.Append("(");
                }

                Visit(sqlUnaryExpression.Operand);
                if (requiresParentheses)
                {
                    Sql.Append(")");
                }

                Sql.Append(")");
                break;
            }

            case ExpressionType.Not
                when sqlUnaryExpression.Type == typeof(bool):
            {
                switch (sqlUnaryExpression.Operand)
                {
                    case InExpression inExpression:
                        GenerateIn(inExpression, negated: true);
                        break;

                    case ExistsExpression existsExpression:
                        GenerateExists(existsExpression, negated: true);
                        break;

                    case LikeExpression likeExpression:
                        GenerateLike(likeExpression, negated: true);
                        break;

                    default:
                        Sql.Append("NOT (");
                        Visit(sqlUnaryExpression.Operand);
                        Sql.Append(")");
                        break;
                }

                break;
            }

            case ExpressionType.Not:
            {
                Sql.Append("~");

                var requiresBrackets = RequiresParentheses(sqlUnaryExpression, sqlUnaryExpression.Operand);
                if (requiresBrackets)
                {
                    Sql.Append("(");
                }

                Visit(sqlUnaryExpression.Operand);
                if (requiresBrackets)
                {
                    Sql.Append(")");
                }

                break;
            }

            case ExpressionType.Equal:
            {
                var requiresBrackets = RequiresParentheses(sqlUnaryExpression, sqlUnaryExpression.Operand);
                if (requiresBrackets)
                {
                    Sql.Append("(");
                }

                Visit(sqlUnaryExpression.Operand);
                if (requiresBrackets)
                {
                    Sql.Append(")");
                }

                // IS NOT VALUED, not IS NULL: a field that is absent, or comes from a LEFT JOIN
                // with no match, is MISSING, and IS NULL is false for MISSING. EF Core's null
                // has to match both.
                Sql.Append(" IS NOT VALUED");
                break;
            }

            case ExpressionType.NotEqual:
            {
                var requiresBrackets = RequiresParentheses(sqlUnaryExpression, sqlUnaryExpression.Operand);
                if (requiresBrackets)
                {
                    Sql.Append("(");
                }

                Visit(sqlUnaryExpression.Operand);
                if (requiresBrackets)
                {
                    Sql.Append(")");
                }

                // IS VALUED, not IS NOT NULL, which is true for MISSING (see above).
                Sql.Append(" IS VALUED");
                break;
            }

            case ExpressionType.Negate:
            {
                Sql.Append("-");
                var requiresBrackets = RequiresParentheses(sqlUnaryExpression, sqlUnaryExpression.Operand);
                if (requiresBrackets)
                {
                    Sql.Append("(");
                }

                Visit(sqlUnaryExpression.Operand);
                if (requiresBrackets)
                {
                    Sql.Append(")");
                }

                break;
            }
        }

        return sqlUnaryExpression;
    }

    protected override Expression VisitSqlConstant(SqlConstantExpression sqlConstantExpression)
    {
        Sql
            .Append(sqlConstantExpression.TypeMapping!.GenerateSqlLiteral(sqlConstantExpression.Value));

        return sqlConstantExpression;
    }

    protected override void GenerateRootCommand(Expression queryExpression)
    {
        switch (queryExpression)
        {
            case SelectExpression selectExpression:
                GenerateTagsHeaderComment(selectExpression.Tags);

                if (selectExpression.IsNonComposedFromSql())
                {
                    GenerateFromSql((FromSqlExpression)selectExpression.Tables[0]);
                }
                else
                {
                    VisitSelect(selectExpression);
                }

                break;

            case UpdateExpression updateExpression:
                GenerateTagsHeaderComment(updateExpression.Tags);
                VisitUpdate(updateExpression);
                break;

            case DeleteExpression deleteExpression:
                GenerateTagsHeaderComment(deleteExpression.Tags);
                VisitDelete(deleteExpression);
                break;

            default:
                base.Visit(queryExpression);
                break;
        }
    }

    /// <summary>
    /// True for a <c>COUNT</c> with no predicate over one table whose
    /// <see cref="CouchbaseQueryHintAnnotationNames.ConsistentCount"/> annotation is true.
    /// </summary>
    private static bool IsConsistentUnfilteredCount(
        SelectExpression selectExpression,
        [NotNullWhen(true)] out TableExpression? table)
    {
        if (selectExpression is { Predicate: null, GroupBy.Count: 0, Tables: [TableExpression singleTable], Projection: [var projection] }
            && projection.Expression is SqlFunctionExpression { Name: "COUNT" }
            && singleTable.FindAnnotation(CouchbaseQueryHintAnnotationNames.ConsistentCount)?.Value is true)
        {
            table = singleTable;
            return true;
        }

        table = null;
        return false;
    }

        /// <inheritdoc />
    protected override Expression VisitSelect(SelectExpression selectExpression)
    {
        var rawScalarProjection = _rawProjectionForNextSelect;
        _rawProjectionForNextSelect = false;

        IDisposable? subQueryIndent = null;
        if (selectExpression.Alias != null)
        {
            Sql.AppendLine("(");
            subQueryIndent =   Sql.Indent();
        }

        if (!TryGenerateWithoutWrappingSelect(selectExpression))
        {
            Sql.Append("SELECT ");

            if (selectExpression.IsDistinct)
            {
                Sql.Append("DISTINCT ");
            }

            GenerateTop(selectExpression);

            if (selectExpression.Projection.Any())
            {
                if (rawScalarProjection && selectExpression.Projection.Count == 1)
                {
                    // A scalar subquery: (SELECT RAW expr ...)[0] is the value itself. Without RAW
                    // each row is an object ({"$1": value}), which no comparison or projection can
                    // use. RAW takes no alias.
                    Sql.Append("RAW ");
                    Visit(selectExpression.Projection[0].Expression);
                }
                else if (selectExpression.Projection.Count == 1 && selectExpression.Alias != null)
                {
                    // Subquery context (used as a WHERE-clause/comparison building block, never
                    // read back by JSON key directly) -- no alias-correctness concerns, just emit
                    // the RAW-prefix logic these shapes need and the bare expression.
                    var expression = selectExpression.Projection.First().Expression;
                    if (expression is SqlFunctionExpression sqlFunctionExpression)
                    {
                        if (sqlFunctionExpression.Name == "COUNT")
                        {
                            Sql.Append("RAW ");
                        }
                    }
                    else if (expression is ExistsExpression existsExpression)
                    {
                        Sql.Append("RAW ");
                    }
                    else if (expression is CouchbaseUnnestValueExpression)
                    {
                        // A single CouchbaseUnnestValueExpression projection is always the
                        // SelectExpression TranslatePrimitiveCollection built for a primitive
                        // collection -- consumed by the surrounding expression tree as an IN-list
                        // source (.Contains()/.Any(predicate)) or similar set-of-scalars context.
                        // N1QL's default `SELECT expr` wraps each row in an object keyed by an
                        // implicit alias (e.g. `{"p": "Bob"}`), which breaks direct value
                        // comparison against a bare scalar -- confirmed via a live-cluster spike
                        // that `'Bob' IN (SELECT p FROM ...)` never matches without this.
                        // `SELECT RAW expr` projects the bare scalar value instead.
                        Sql.Append("RAW ");
                    }
                    GenerateList(selectExpression.Projection, e => Visit(e));
                }
                else if (selectExpression.Alias == null)
                {
                    // Top-level SELECT (including the single-projection case, e.g. a bare
                    // `.Select(x => x.Scalar)`): each row becomes a JSON object keyed by alias, so
                    // two projections sharing an effective alias (e.g. a collection Include where
                    // the principal and dependent both expose `rating` / `blogId`) would collide on
                    // a single key. Emit a unique alias for every colliding projection, aligned
                    // with the alias array built in CouchbaseShapedQueryCompilingExpressionVisitor.
                    var uniqueAliases = CouchbaseProjectionAliases.ComputeUnique(selectExpression.Projection);
                    var emitted = new List<(ProjectionExpression Projection, string Alias)>();
                    for (var i = 0; i < selectExpression.Projection.Count; i++)
                    {
                        emitted.Add((selectExpression.Projection[i], uniqueAliases[i]));
                    }

                    var raw = selectExpression.Projection.Count == 1
                        && selectExpression.Projection[0].Expression is SqlFunctionExpression { Name: "COUNT" } or ExistsExpression or CouchbaseUnnestValueExpression;
                    if (raw)
                    {
                        Sql.Append("RAW ");
                    }

                    GenerateList(emitted, e =>
                    {
                        if (raw)
                        {
                            // RAW takes no alias; the reader gives a bare value to every slot.
                            Visit(e.Projection.Expression);
                            return;
                        }

                        // Append AS when the unique alias differs from what the projection would
                        // emit on its own (keeps non-colliding queries byte-identical), OR when the
                        // projection needs one unconditionally (a META(alias).field column, or a
                        // JSON container stored under a different field name, which N1QL's own
                        // implicit naming cannot key correctly -- see
                        // CouchbaseProjectionAliases.NeedsExplicitAlias).
                        if (e.Alias != CouchbaseProjectionAliases.EffectiveAlias(e.Projection)
                            || CouchbaseProjectionAliases.NeedsExplicitAlias(e.Projection))
                        {
                            Visit(e.Projection.Expression);
                            Sql.Append(AliasSeparator)
                                .Append(Dependencies.SqlGenerationHelper.DelimitIdentifier(e.Alias));
                        }
                        else
                        {
                            Visit(e.Projection);
                        }
                    });
                }
                else
                {
                    // Sub-query SELECT: its projected column names are referenced by the enclosing
                    // query's join/column expressions, so they must not be renamed. Dedupe by
                    // alias to avoid emitting an identical column twice.
                    var dedupedProjections = new Dictionary<string, ProjectionExpression>();
                    foreach (var expression in selectExpression.Projection)
                    {
                        dedupedProjections.TryAdd(expression.Alias, expression);
                    }

                    GenerateList(dedupedProjections.Values.ToList(), e => Visit(e));
                }
            }
            else
            {
                GenerateEmptyProjection(selectExpression);
            }

            if (selectExpression.Tables.Any())
            {
                Sql.AppendLine().Append("FROM ");

                GenerateList(selectExpression.Tables, e => Visit(e), sql => sql.AppendLine());
            }
            else
            {
                GeneratePseudoFromClause();
            }

            if (selectExpression.Predicate != null)
            {
                Sql.AppendLine().Append("WHERE ");

                Visit(selectExpression.Predicate);
            }
            else if (IsConsistentUnfilteredCount(selectExpression, out var countedTable))
            {
                // True for every document; makes the count use the primary index instead of a
                // CountScan. See CouchbaseQueryHintAnnotationNames.ConsistentCount.
                Sql.AppendLine().Append("WHERE META(")
                    .Append(Dependencies.SqlGenerationHelper.DelimitIdentifier(countedTable.Alias))
                    .Append(").id IS NOT MISSING");
            }

            if (selectExpression.GroupBy.Count > 0)
            {
                Sql.AppendLine().Append("GROUP BY ");

                GenerateList(selectExpression.GroupBy, e => Visit(e));
            }

            if (selectExpression.Having != null)
            {
                Sql.AppendLine().Append("HAVING ");

                Visit(selectExpression.Having);
            }

            GenerateOrderings(selectExpression);
            GenerateLimitOffset(selectExpression);
        }

        if (selectExpression.Alias != null)
        {
            subQueryIndent!.Dispose();

            Sql.AppendLine()
                .Append(")")
                .Append(AliasSeparator)
                .Append(Dependencies.SqlGenerationHelper.DelimitIdentifier(selectExpression.Alias));
        }

        return selectExpression;
    }

    /// <summary>
    /// Renders a scalar subquery (e.g. <c>.Count()</c>/<c>.Sum()</c>/<c>.Max()</c> used in a
    /// comparison) with a trailing <c>[0]</c> array-subscript. Confirmed via a live-cluster spike:
    /// unlike ANSI SQL, N1QL's parenthesized-subquery-as-expression syntax always evaluates to an
    /// ARRAY of the subquery's result rows, even for a single-row/single-column result -- e.g.
    /// <c>(SELECT RAW COUNT(*) FROM t.public_likes AS p) = 3</c> silently never matches, comparing
    /// <c>[3]</c> against <c>3</c>, while the identical query with a trailing <c>[0]</c> correctly
    /// unwraps the one-element array to the bare scalar. <see cref="ExistsExpression"/> and
    /// <see cref="InExpression"/>'s <c>Subquery</c> shape are unaffected -- N1QL gives
    /// <c>EXISTS (...)</c>/<c>... IN (...)</c> their own dedicated boolean semantics that don't
    /// go through this array-valued-expression path (both already render correctly without it).
    /// </summary>
    protected override Expression VisitScalarSubquery(ScalarSubqueryExpression scalarSubqueryExpression)
    {
        Sql.AppendLine("(");
        using (Sql.Indent())
        {
            _rawProjectionForNextSelect = true;
            Visit(scalarSubqueryExpression.Subquery);
            _rawProjectionForNextSelect = false;
        }

        Sql.Append(")[0]");

        return scalarSubqueryExpression;
    }

    protected override void GenerateExists(ExistsExpression existsExpression, bool negated)
    {
        if (negated)
        {
            Sql.Append("NOT ");
        }

        Sql.AppendLine("EXISTS (");

        using (Sql.Indent())
        {
            Visit(existsExpression.Subquery);
        }

        Sql.Append(")");
    }

    /// <summary>
    /// Dispatch point for provider-specific extension expression types (<see cref="ExpressionType.Extension"/>).
    /// <see cref="CouchbaseUnnestExpression"/>, <see cref="CouchbaseUnnestValueExpression"/>,
    /// <see cref="CouchbaseArrayIndexExpression"/>, and <see cref="CouchbaseArrayConstantExpression"/>
    /// are the only ones this provider introduces; anything else falls through to the base
    /// dispatcher (which itself handles all of EF Core's own stock extension node types --
    /// <see cref="TableExpression"/>, <see cref="ColumnExpression"/>, etc.).
    /// </summary>
    protected override Expression VisitExtension(Expression node)
        => node switch
        {
            CouchbaseUnnestExpression unnestExpression => GenerateUnnest(unnestExpression),
            CouchbaseJsonArrayExpression jsonArrayExpression => GenerateJsonArray(jsonArrayExpression),
            CouchbaseUnnestValueExpression valueExpression => GenerateUnnestValue(valueExpression),
            CouchbaseArrayIndexExpression arrayIndexExpression => GenerateArrayIndex(arrayIndexExpression),
            CouchbaseArrayConstantExpression arrayConstantExpression => GenerateArrayConstant(arrayConstantExpression),
            _ => base.VisitExtension(node),
        };

    /// <summary>
    /// Renders a bare reference to a <see cref="CouchbaseUnnestExpression"/>'s alias -- see that
    /// expression type's remarks for why this, not a named <c>alias.value</c> column reference, is
    /// the correct projection for N1QL's <c>FROM arrayExpr AS alias</c> (confirmed via a
    /// live-cluster spike: the SQLite-style <c>alias.value</c> shape silently evaluates to MISSING
    /// for every row and returns an empty result set, no error).
    /// </summary>
    private Expression GenerateUnnestValue(CouchbaseUnnestValueExpression valueExpression)
    {
        Sql.Append(Dependencies.SqlGenerationHelper.DelimitIdentifier(valueExpression.Alias));
        return valueExpression;
    }

    /// <summary>
    /// Renders <c>&lt;arrayExpr&gt; AS &lt;alias&gt;</c> as the sole FROM-clause term of the
    /// wrapping <see cref="SelectExpression"/> that
    /// <see cref="CouchbaseQueryableMethodTranslatingExpressionVisitor.TranslatePrimitiveCollection"/>
    /// built for a scalar primitive-collection property. Deliberately omits the literal <c>UNNEST</c>
    /// keyword: confirmed via a live-cluster spike that this Couchbase Server version rejects
    /// <c>UNNEST</c> as the primary/sole FROM-term ("UNNEST (reserved word)") -- it's only valid as a
    /// secondary/join-like term following a real keyspace-ref. A bare correlated array expression as
    /// the primary FROM-term (no <c>UNNEST</c> keyword at all) is confirmed to work correctly,
    /// including inside a correlated subquery, which is the only shape
    /// <see cref="CouchbaseUnnestExpression"/> is ever used in. No positional/ordinal alias either --
    /// see that method's remarks for why (this Couchbase Server version also rejects
    /// <c>UNNEST ... AT alias</c>).
    /// </summary>
    private Expression GenerateUnnest(CouchbaseUnnestExpression unnestExpression)
    {
        var helper = Dependencies.SqlGenerationHelper;

        Visit(unnestExpression.ArrayExpression);
        Sql.Append(" AS ").Append(helper.DelimitIdentifier(unnestExpression.Alias!));

        return unnestExpression;
    }

    /// <summary>
    /// Renders N1QL's native array-subscript syntax (<c>arrayExpr[indexExpr]</c>), built by
    /// <see cref="CouchbaseQueryableMethodTranslatingExpressionVisitor.TranslateElementAtOrDefault"/>
    /// for <c>.ElementAt(i)</c>/indexer access over a scalar primitive-collection property.
    /// </summary>
    private Expression GenerateArrayIndex(CouchbaseArrayIndexExpression arrayIndexExpression)
    {
        Visit(arrayIndexExpression.Array);
        Sql.Append("[");
        Visit(arrayIndexExpression.Index);
        Sql.Append("]");

        return arrayIndexExpression;
    }

    /// <summary>
    /// Renders an inline N1QL array literal (<c>[e1, e2, ...]</c>), built by
    /// <see cref="CouchbaseSqlTranslatingExpressionVisitor.GenerateGreatest"/>/<c>GenerateLeast</c>
    /// to supply the single array argument <c>ARRAY_MAX</c>/<c>ARRAY_MIN</c> require.
    /// </summary>
    private Expression GenerateArrayConstant(CouchbaseArrayConstantExpression arrayConstantExpression)
    {
        Sql.Append("[");
        for (var i = 0; i < arrayConstantExpression.Elements.Count; i++)
        {
            if (i > 0)
            {
                Sql.Append(", ");
            }

            Visit(arrayConstantExpression.Elements[i]);
        }

        Sql.Append("]");

        return arrayConstantExpression;
    }

    /// <summary>
    /// A parameter holding a whole complex value (comparing <c>c.Address == address</c>) is sent as
    /// JSON text, and SQL++ never treats a string as equal to an object, so it is decoded first.
    /// </summary>
    protected override Expression VisitSqlParameter(SqlParameterExpression sqlParameterExpression)
    {
        if (sqlParameterExpression.TypeMapping is not CouchbaseJsonTypeMapping)
        {
            return base.VisitSqlParameter(sqlParameterExpression);
        }

        Sql.Append("DECODE_JSON(");
        base.VisitSqlParameter(sqlParameterExpression);
        Sql.Append(")");
        return sqlParameterExpression;
    }

    /// <summary>
    /// A value inside a complex type (or an owned type mapped to JSON). Its container is a field of
    /// the document, so the path is plain SQL++ member access: <c>`d`.`ShippingAddress`.`ZipCode`</c>,
    /// <c>`d`.`Reviews`[0]</c>.
    /// </summary>
    protected override Expression VisitJsonScalar(JsonScalarExpression jsonScalarExpression)
    {
        Visit(jsonScalarExpression.Json);
        GenerateJsonPath(jsonScalarExpression.Path);
        return jsonScalarExpression;
    }

    // A path into a JSON value as SQL++ member and subscript access: .`Address`.`Lines`[0].
    private void GenerateJsonPath(IReadOnlyList<PathSegment> path)
    {
        foreach (var segment in path)
        {
            if (segment.PropertyName is { } propertyName)
            {
                Sql.Append(".").Append(Dependencies.SqlGenerationHelper.DelimitIdentifier(propertyName));
            }
            else if (segment.ArrayIndex is { } arrayIndex)
            {
                Sql.Append("[");
                Visit(arrayIndex);
                Sql.Append("]");
            }
        }
    }

    /// <summary>
    /// Renders a JSON collection as one row per element, each the element with its position added
    /// when the query reads it (see <see cref="CouchbaseJsonArrayExpression"/>).
    /// </summary>
    private Expression GenerateJsonArray(CouchbaseJsonArrayExpression jsonArrayExpression)
    {
        var helper = Dependencies.SqlGenerationHelper;

        // Nothing reads the positions (EF drops the ordering inside COUNT, EXISTS and the like), so
        // the array itself is the rowset: FROM `b`.`ContactMethods` AS `c`.
        if (!_jsonArraysNeedingOrdinals.Contains(jsonArrayExpression.Alias!))
        {
            Visit(jsonArrayExpression.JsonExpression);
            GenerateJsonPath(jsonArrayExpression.Path);
            Sql.Append(" AS ").Append(helper.DelimitIdentifier(jsonArrayExpression.Alias!));
            return jsonArrayExpression;
        }

        Sql.Append("ARRAY OBJECT_ADD(__v, \"")
            .Append(CouchbaseJsonArrayExpression.OrdinalColumnName)
            .Append("\", __i) FOR __i:__v IN ");
        Visit(jsonArrayExpression.JsonExpression);
        GenerateJsonPath(jsonArrayExpression.Path);
        Sql.Append(" END AS ").Append(helper.DelimitIdentifier(jsonArrayExpression.Alias!));
        return jsonArrayExpression;
    }

    protected override Expression VisitTable(TableExpression tableExpression)
    {
        //NOTE: TableExpression is a sealed class so cannot be overridden without
        //bring it inside this assembly which then requires the TableExpressionBase to
        //be moved into this assembly as Alias field is internal.

        // Parse once per distinct table name and cache.
        var keyspace = _tableNameCache.GetOrAdd(
            tableExpression.Name,
            static name => CouchbaseKeyspace.Parse(name));

        // Use the provider's SqlGenerationHelper to quote and escape each keyspace segment.
        // DelimitIdentifier splits on '.' and applies EscapeIdentifier (backtick-doubling)
        // per segment, keeping this path consistent with all other identifier quoting in
        // the provider and safe against names that might contain backtick characters.
        Sql.Append(Dependencies.SqlGenerationHelper.DelimitIdentifier(keyspace.ToString()))
            .Append(AliasSeparator)
            .Append(Dependencies.SqlGenerationHelper.DelimitIdentifier(tableExpression.Alias));

        AppendUseIndexHint(tableExpression);
        AppendUseHashHint(tableExpression);

        return tableExpression;
    }

    /// <summary>
    /// Renders a <c>UseIndex</c> hint (see <see cref="CouchbaseQueryHintAnnotationNames.UseIndex"/>)
    /// stashed on <paramref name="table"/> as N1QL's <c>USE INDEX(name USING GSI|FTS)</c>, right
    /// after the table's alias -- the exact placement N1QL requires
    /// (<see href="https://docs.couchbase.com/server/current/n1ql/n1ql-language-reference/from.html"/>).
    /// No-op if the table carries no such annotation.
    /// </summary>
    private void AppendUseIndexHint(TableExpressionBase table)
    {
        // A type pattern like "string indexName" never matches a null first element, so a
        // no-name hint (legitimate -- broadens to "any index of the given type") would silently
        // fail to match here and never render. "var" always matches regardless of nullness.
        if (table.FindAnnotation(CouchbaseQueryHintAnnotationNames.UseIndex)?.Value is not
            (var indexNameObj, CouchbaseIndexType indexType))
        {
            return;
        }

        var indexName = (string?)indexNameObj;
        var indexTypeText = indexType switch
        {
            CouchbaseIndexType.Gsi => "GSI",
            CouchbaseIndexType.Fts => "FTS",
            _ => throw new ArgumentOutOfRangeException(
                nameof(indexType), indexType, $"Unsupported {nameof(CouchbaseIndexType)} value."),
        };

        Sql.Append(" USE INDEX(");
        if (indexName != null)
        {
            Sql.Append(Dependencies.SqlGenerationHelper.DelimitIdentifier(indexName)).Append(" ");
        }

        Sql.Append("USING ").Append(indexTypeText).Append(")");
    }

    /// <summary>
    /// Renders a <c>UseHash</c> hint (see <see cref="CouchbaseQueryHintAnnotationNames.UseHash"/>)
    /// stashed on <paramref name="table"/> as N1QL's <c>USE HASH(BUILD|PROBE)</c>, right after the
    /// joined table's alias, before the join's <c>ON</c> clause.
    /// </summary>
    private void AppendUseHashHint(TableExpressionBase table)
    {
        if (table.FindAnnotation(CouchbaseQueryHintAnnotationNames.UseHash)?.Value is not CouchbaseHashHintType hashType)
        {
            return;
        }

        var hashTypeText = hashType switch
        {
            CouchbaseHashHintType.Build => "BUILD",
            CouchbaseHashHintType.Probe => "PROBE",
            _ => throw new ArgumentOutOfRangeException(
                nameof(hashType), hashType, $"Unsupported {nameof(CouchbaseHashHintType)} value."),
        };

        Sql.Append(" USE HASH(").Append(hashTypeText).Append(")");
    }

    private static readonly HashSet<string> DateTimeStrFunctionNames =
        new(StringComparer.Ordinal) { "NOW_UTC", "NOW_LOCAL", "DATE_TRUNC_STR", "DATE_PART_STR", "DATE_ADD_STR" };

    private static readonly HashSet<ExpressionType> ComparisonOperators = new()
    {
        ExpressionType.Equal, ExpressionType.NotEqual,
        ExpressionType.LessThan, ExpressionType.LessThanOrEqual,
        ExpressionType.GreaterThan, ExpressionType.GreaterThanOrEqual,
    };

    /// <summary>
    /// Guards against a confirmed structural limitation: <see cref="DateTime.UtcNow"/>/
    /// <see cref="DateTime.Now"/>/<see cref="DateTime.Today"/> have no associated property, so
    /// <see cref="Metadata.UnixMillisDateTimeAttribute"/>-mapped properties (stored as a
    /// <c>NUMBER</c>) cannot be compared against them directly -- each side of a comparison is
    /// translated independently, with the static member's <c>_STR</c>-family N1QL function chosen
    /// before any binary-expression-level context exists to know it's being compared against a
    /// millis column. Confirmed empirically: EF Core's binary-comparison type inference does not
    /// (and structurally cannot) retroactively change an already-built function call. Rather than
    /// silently comparing a <c>NUMBER</c> against a <c>_STR</c> function's string result (which
    /// would produce a wrong-but-plausible-looking query), detect the shape here and throw --
    /// mirrors this provider's established "fail loud instead of silently wrong" pattern.
    /// </summary>
    protected override Expression VisitSqlBinary(SqlBinaryExpression sqlBinaryExpression)
    {
        if (ComparisonOperators.Contains(sqlBinaryExpression.OperatorType))
        {
            CheckForMismatchedDateTimeStorageComparison(sqlBinaryExpression.Left, sqlBinaryExpression.Right);
            CheckForMismatchedDateTimeStorageComparison(sqlBinaryExpression.Right, sqlBinaryExpression.Left);
        }

        // Two whole complex values (objects or arrays). SQL++ compares objects field by field, and a
        // null field makes the whole comparison NULL, so two identical addresses with a null
        // AddressLine2 would not be equal. Their JSON encodings compare as plain strings instead:
        // both sides are encoded by the server from its own parsed values, so field order and
        // number formatting agree.
        if (sqlBinaryExpression.OperatorType is ExpressionType.Equal or ExpressionType.NotEqual
            && (sqlBinaryExpression.Left.TypeMapping is JsonTypeMapping || sqlBinaryExpression.Right.TypeMapping is JsonTypeMapping))
        {
            Sql.Append("ENCODE_JSON(");
            Visit(sqlBinaryExpression.Left);
            Sql.Append(")").Append(GetOperator(sqlBinaryExpression)).Append("ENCODE_JSON(");
            Visit(sqlBinaryExpression.Right);
            Sql.Append(")");
            return sqlBinaryExpression;
        }

        return base.VisitSqlBinary(sqlBinaryExpression);
    }

    private static void CheckForMismatchedDateTimeStorageComparison(SqlExpression millisSide, SqlExpression strSide)
    {
        if (UnixMillisDateTimeConverter.IsUnixMillis(millisSide.TypeMapping)
            && strSide is SqlFunctionExpression { IsBuiltIn: true, Name: var name }
            && DateTimeStrFunctionNames.Contains(name))
        {
            throw new NotSupportedException(
                "Comparing a [UnixMillisDateTime] property directly against DateTime.UtcNow/.Now/.Today "
                + "is not supported -- these static members have no associated property, so they cannot "
                + "be translated as milliseconds to match. Capture the value into a local variable before "
                + "the query instead, e.g. `var now = DateTime.UtcNow; ... .Where(x => x.MillisProp > now)`.");
        }
    }

    protected override Expression VisitColumn(ColumnExpression columnExpression)
    {
        var helper = Dependencies.SqlGenerationHelper;
        var metaField = CouchbaseProjectionAliases.GetMetaField(columnExpression);
        if (metaField != null)
        {
            // META() takes no keyspace parameter when the alias is the one being indexed/queried --
            // https://docs.couchbase.com/server/current/n1ql/n1ql-language-reference/indexing-meta-info.html
            // Deliberately no alias appended here -- CouchbaseProjectionAliases.EffectiveAlias
            // already knows this renders as the lowercase field name (e.g. "id"), not the
            // property's own name, so the outer projection-list loop in VisitSelect adds an
            // explicit AS whenever the property name differs, exactly like any other projection.
            Sql.Append("META(")
                .Append(helper.DelimitIdentifier(columnExpression.TableAlias))
                .Append(").")
                .Append(metaField.ToLowerInvariant());
            return columnExpression;
        }

        var propertyName = CouchbaseJsonFieldNames.FindRenamedField(columnExpression) ?? columnExpression.Name;

        Sql.Append(helper.DelimitIdentifier(columnExpression.TableAlias))
            .Append(".")
            .Append(helper.DelimitIdentifier(propertyName));

        return columnExpression;
    }

    public override IRelationalCommand GetCommand(Expression queryExpression)
    {
        _jsonArraysNeedingOrdinals = OrdinalReferenceCollector.Collect(queryExpression);
        return base.GetCommand(queryExpression);
    }

    // The aliases of the JSON collections whose element positions the query reads (to keep the
    // array's order, or to index it); see GenerateJsonArray.
    private HashSet<string> _jsonArraysNeedingOrdinals = [];

    private sealed class OrdinalReferenceCollector : ExpressionVisitor
    {
        private readonly HashSet<string> _aliases = [];

        public static HashSet<string> Collect(Expression expression)
        {
            var collector = new OrdinalReferenceCollector();
            collector.Visit(expression);
            return collector._aliases;
        }

        protected override Expression VisitExtension(Expression node)
        {
            if (node is ColumnExpression { Name: CouchbaseJsonArrayExpression.OrdinalColumnName } column)
            {
                _aliases.Add(column.TableAlias);
                return node;
            }

            switch (node)
            {
                // Only the parts the generator renders: a select's identifier columns (which EF
                // keeps for its own bookkeeping) are not in the SQL.
                case SelectExpression select:
                    foreach (var projection in select.Projection)
                    {
                        Visit(projection.Expression);
                    }

                    foreach (var table in select.Tables)
                    {
                        Visit(table);
                    }

                    Visit(select.Predicate);
                    foreach (var groupBy in select.GroupBy)
                    {
                        Visit(groupBy);
                    }

                    Visit(select.Having);
                    foreach (var ordering in select.Orderings)
                    {
                        Visit(ordering.Expression);
                    }

                    Visit(select.Offset);
                    Visit(select.Limit);
                    return node;

                // Shaped queries hold their SQL in QueryExpression, which the default traversal skips.
                case ShapedQueryExpression shaped:
                    return Visit(shaped.QueryExpression);

                default:
                    return base.VisitExtension(node);
            }
        }
    }

    protected override string GetOperator(SqlBinaryExpression binaryExpression)
    {
        ArgumentNullException.ThrowIfNull(binaryExpression);

        return binaryExpression.OperatorType == ExpressionType.Add
            && binaryExpression.Type == typeof(string)
                ? " || "
                : base.GetOperator(binaryExpression);
    }

    protected override void GenerateLimitOffset(SelectExpression selectExpression)
    {
        ArgumentNullException.ThrowIfNull(selectExpression);

        // SQL++ takes OFFSET without LIMIT. There is no "no limit" value: LIMIT -1 returns no rows.
        if (selectExpression.Limit != null)
        {
            Sql.AppendLine()
                .Append("LIMIT ");

            Visit(selectExpression.Limit);
        }

        if (selectExpression.Offset != null)
        {
            if (selectExpression.Limit != null)
            {
                Sql.Append(" ");
            }
            else
            {
                Sql.AppendLine();
            }

            Sql.Append("OFFSET ");

            Visit(selectExpression.Offset);
        }
    }

    protected override void GenerateSetOperationOperand(SetOperationBase setOperation, SelectExpression operand)
    {
        ArgumentNullException.ThrowIfNull(setOperation);
        ArgumentNullException.ThrowIfNull(operand);

        Visit(operand);
    }

    private void GenerateFromSql(FromSqlExpression fromSqlExpression)
    {
        var sql = fromSqlExpression.Sql;
        string[]? substitutions;

        switch (fromSqlExpression.Arguments)
        {
            case ConstantExpression { Value: CompositeRelationalParameter compositeRelationalParameter }:
            {
                var subParameters = compositeRelationalParameter.RelationalParameters;
                substitutions = new string[subParameters.Count];
                for (var i = 0; i < subParameters.Count; i++)
                {
                    substitutions[i] = Dependencies.SqlGenerationHelper.GenerateParameterNamePlaceholder(subParameters[i].InvariantName);
                }

                Sql.AddParameter(compositeRelationalParameter);
                break;
            }

            case ConstantExpression { Value: object[] constantValues }:
            {
                substitutions = new string[constantValues.Length];
                for (var i = 0; i < constantValues.Length; i++)
                {
                    var value = constantValues[i];
                    if (value is RawRelationalParameter rawRelationalParameter)
                    {
                        substitutions[i] = Dependencies.SqlGenerationHelper.GenerateParameterNamePlaceholder(rawRelationalParameter.InvariantName);
                       Sql.AddParameter(rawRelationalParameter);
                    }
                    else if (value is SqlConstantExpression sqlConstantExpression)
                    {
                        substitutions[i] = sqlConstantExpression.TypeMapping!.GenerateSqlLiteral(sqlConstantExpression.Value);
                    }
                }

                break;
            }

            default:
                throw new ArgumentOutOfRangeException(
                    nameof(fromSqlExpression),
                    fromSqlExpression.Arguments,
                    RelationalStrings.InvalidFromSqlArguments(
                        fromSqlExpression.Arguments.GetType(),
                        fromSqlExpression.Arguments is ConstantExpression constantExpression
                            ? constantExpression.Value?.GetType()
                            : null));
        }

        // ReSharper disable once CoVariantArrayConversion
        // InvariantCulture not needed since substitutions are all strings
        sql = string.Format(sql, substitutions);

        Sql.AppendLines(sql);
    }

    protected override Expression VisitSqlFunction(SqlFunctionExpression sqlFunctionExpression)
    {
        // N1QL's AVG() natively returns a double for any numeric input. Strip the TONUMBER()
        // that EF Core injects for int/long arguments — it is unnecessary in SQL++ and can
        // trigger a CouchbaseParsingException on some server versions (NCBC-3891).
        //
        // Guard: only strip the Convert node when the target type is numeric (the same set that
        // VisitSqlUnary routes to TONUMBER). ExpressionType.Convert is also used for TOSTRING and
        // TOBOOLEAN — those must be left intact even though AVG(TOSTRING/TOBOOLEAN) is not valid
        // standard SQL, because a custom translator could theoretically produce such a tree.
        if (sqlFunctionExpression.IsBuiltIn
            && sqlFunctionExpression.Name == "AVG"
            && sqlFunctionExpression.Arguments is { Count: 1 } avgArguments
            && avgArguments[0] is SqlUnaryExpression
                { OperatorType: ExpressionType.Convert } numericCast
            && IsNumericType(numericCast.Type))
        {
            Sql.Append("AVG(");
            Visit(numericCast.Operand);
            Sql.Append(")");
            return sqlFunctionExpression;
        }

        // CouchbaseMissingValuedMethodTranslator carries EF.Functions.IsMissing/IsNotMissing/
        // IsValued/IsNotValued as a marker SqlFunctionExpression, since there's no valid
        // "function-call" rendering for N1QL's IS [NOT] MISSING/VALUED family -- they're postfix
        // operators on an operand, not callable functions taking parenthesized arguments.
        if (sqlFunctionExpression.Arguments is { Count: 1 } postfixArguments
            && PostfixOperatorText.TryGetValue(sqlFunctionExpression.Name, out var postfixOperatorText))
        {
            Sql.Append("(");
            Visit(postfixArguments[0]);
            Sql.Append(") ").Append(postfixOperatorText);
            return sqlFunctionExpression;
        }

        if (sqlFunctionExpression.IsBuiltIn)
        {
            if (sqlFunctionExpression.Instance != null)
            {
                Visit(sqlFunctionExpression.Instance);
                Sql.Append(".");
            }

            // EF Core's own SqlExpressionFactory.Coalesce() builds a builtin "COALESCE" function
            // for '??' -- N1QL has no COALESCE function at all (it has IFMISSINGORNULL/IFNULL/NVL),
            // so this would otherwise reach the server as invalid SQL++ and fail only at
            // query-execution time, not at translation time. IFMISSINGORNULL is the semantically
            // correct choice, not just a renaming: a Couchbase document field can be genuinely
            // MISSING (absent from the JSON entirely), not just JSON null, and IFMISSINGORNULL is
            // the only one of the three that treats both the same way '??' does in C#. EF Core
            // flattens a chain (`a ?? b ?? c`) into a single N-ary COALESCE(a, b, c) call rather
            // than nesting it, and IFMISSINGORNULL also accepts an arbitrary number of arguments,
            // so a straight name substitution is correct regardless of argument count.
            Sql.Append(sqlFunctionExpression.Name == "COALESCE" ? "IFMISSINGORNULL" : sqlFunctionExpression.Name);
        }
        else
        {
            if (!string.IsNullOrEmpty(sqlFunctionExpression.Schema))
            {
                Sql
                    .Append(Dependencies.SqlGenerationHelper.DelimitIdentifier(sqlFunctionExpression.Schema))
                    .Append(".");
            }

            Sql
                .Append(Dependencies.SqlGenerationHelper.DelimitIdentifier(sqlFunctionExpression.Name));
        }

        if (!sqlFunctionExpression.IsNiladic)
        {
            Sql.Append("(");
            GenerateList(sqlFunctionExpression.Arguments, e => Visit(e));
            Sql.Append(")");
        }

        return sqlFunctionExpression;
    }

    /// <summary>
    ///     Generates SQL for the IN expression.
    /// </summary>
    /// <param name="inExpression">The expression to visit.</param>
    /// <param name="negated">Whether the given <paramref name="inExpression" /> is negated.</param>
    protected override void GenerateIn(InExpression inExpression, bool negated)
    {
        Visit(inExpression.Item);

        // N1QL's array-literal IN syntax (`x IN [1, 2, 3]`) only applies to a flat Values list --
        // a Subquery-shaped InExpression (e.g. `.Contains()` over a queryable source, including
        // this provider's own UNNEST-backed primitive collections) is a real correlated/uncorrelated
        // SELECT and must use standard parenthesized subquery-IN syntax instead. Confirmed
        // pre-existing: `InExpression.Values`/`.Subquery` are mutually-exclusive alternate shapes of
        // the same node type, and this method previously always bracketed both the same way --
        // harmless as long as nothing produced the Subquery shape, until primitive collections did.
        if (inExpression.Values is not null)
        {
            Sql.Append(negated ? " NOT IN [" : " IN [");
            GenerateList(inExpression.Values, e => Visit(e));
            Sql.Append("]");
        }
        else
        {
            Sql.Append(negated ? " NOT IN (" : " IN (");
            Sql.AppendLine();

            using (Sql.Indent())
            {
                // x IN (SELECT ...) compares x with each row, so each row must be the bare value.
                _rawProjectionForNextSelect = true;
                Visit(inExpression.Subquery);
            }

            Sql.AppendLine();
            Sql.Append(")");
        }
    }

    private void GenerateList<T>(
        IReadOnlyList<T> items,
        Action<T> generationAction,
        Action<IRelationalCommandBuilder>? joinAction = null)
    {
        joinAction ??= (isb => isb.Append(", "));

        for (var i = 0; i < items.Count; i++)
        {
            if (i > 0)
            {
                joinAction(Sql);
            }

            generationAction(items[i]);
        }
    }

    /// <summary>
    /// Maps <see cref="CouchbaseMissingValuedMethodTranslator"/>'s internal marker function names
    /// to the N1QL postfix operator text <see cref="VisitSqlFunction"/> substitutes for them.
    /// </summary>
    private static readonly Dictionary<string, string> PostfixOperatorText = new()
    {
        [CouchbaseMissingValuedMethodTranslator.IsMissingFunctionName] = "IS MISSING",
        [CouchbaseMissingValuedMethodTranslator.IsNotMissingFunctionName] = "IS NOT MISSING",
        [CouchbaseMissingValuedMethodTranslator.IsValuedFunctionName] = "IS VALUED",
        [CouchbaseMissingValuedMethodTranslator.IsNotValuedFunctionName] = "IS NOT VALUED",
    };

    /// <summary>
    /// Returns <c>true</c> for CLR types that <see cref="VisitSqlUnary"/> maps to
    /// <c>TONUMBER()</c> — the same exhaustive list used in that switch statement.
    /// Used to narrow the AVG-stripping guard so that Convert-to-string and
    /// Convert-to-bool cases are not accidentally removed (NCBC-3891).
    /// </summary>
    private static bool IsNumericType(Type type)
        => type == typeof(double)
        || type == typeof(float)
        || type == typeof(decimal)
        || type == typeof(int)
        || type == typeof(uint)
        || type == typeof(long)
        || type == typeof(ulong)
        || type == typeof(short)
        || type == typeof(ushort);
}

/* ************************************************************
 *
 *    @author Couchbase <info@couchbase.com>
 *    @copyright 2025 Couchbase, Inc.
 *
 *    Licensed under the Apache License, Version 2.0 (the "License");
 *    you may not use this file except in compliance with the License.
 *    You may obtain a copy of the License at
 *
 *        http://www.apache.org/licenses/LICENSE-2.0
 *
 *    Unless required by applicable law or agreed to in writing, software
 *    distributed under the License is distributed on an "AS IS" BASIS,
 *    WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 *    See the License for the specific language governing permissions and
 *    limitations under the License.
 *
 * ************************************************************/