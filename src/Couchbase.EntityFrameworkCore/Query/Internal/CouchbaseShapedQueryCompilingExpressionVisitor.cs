// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using Couchbase.Query;
using System.Reflection;
using System.Reflection.Metadata;
using Couchbase.EntityFrameworkCore.Extensions;
using Couchbase.EntityFrameworkCore.Infrastructure;
using Couchbase.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.Internal;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Constant = System.Linq.Expressions.ConstantExpression;

namespace Couchbase.EntityFrameworkCore.Query.Internal;

public class CouchbaseShapedQueryCompilingExpressionVisitor : RelationalShapedQueryCompilingExpressionVisitor
{
    private readonly IBucketProvider _bucketProvider;
    private readonly ICouchbaseDbContextOptionsBuilder _couchbaseDbContextOptionsBuilder;
    private readonly ISet<string> _tags;
    private readonly Type _contextType;
    private readonly bool _threadSafetyChecksEnabled;
    private readonly bool _detailedErrorsEnabled;

    /// <summary>
    ///     Creates a new instance of the <see cref="ShapedQueryCompilingExpressionVisitor" /> class.
    /// </summary>
    /// <param name="dependencies">Parameter object containing dependencies for this class.</param>
    /// <param name="relationalDependencies">Parameter object containing relational dependencies for this class.</param>
    /// <param name="queryCompilationContext">The query compilation context object to use.</param>
    public CouchbaseShapedQueryCompilingExpressionVisitor(
        ShapedQueryCompilingExpressionVisitorDependencies dependencies,
        RelationalShapedQueryCompilingExpressionVisitorDependencies relationalDependencies,
        QueryCompilationContext queryCompilationContext,
        IBucketProvider bucketProvider,
        ICouchbaseDbContextOptionsBuilder couchbaseDbContextOptionsBuilder)
        : base(dependencies, relationalDependencies, queryCompilationContext)
    {
        _bucketProvider = bucketProvider;
        _couchbaseDbContextOptionsBuilder = couchbaseDbContextOptionsBuilder;
        _tags = queryCompilationContext.Tags;
        _contextType = queryCompilationContext.ContextType;
        _threadSafetyChecksEnabled = dependencies.CoreSingletonOptions.AreThreadSafetyChecksEnabled;
        _detailedErrorsEnabled = dependencies.CoreSingletonOptions.AreDetailedErrorsEnabled;
    }

    /// <summary>
    /// Walks the shaper expression and records root-level <see cref="NavigationInclude"/> nodes
    /// (those with a concrete <see cref="INavigation"/>) into the compilation context.
    /// ThenInclude chains are embedded inside collection/reference shaper expressions and are
    /// resolved during Phase 4.
    /// </summary>
    private void CollectNavigationIncludes(Expression shaperExpression)
    {
        if (QueryCompilationContext is not CouchbaseQueryCompilationContext ctx)
            return;

        PopulateNavigationIncludes(shaperExpression, ctx.NavigationIncludes);
    }

    /// <summary>
    /// Populates <paramref name="target"/> with root-level <see cref="NavigationInclude"/> nodes
    /// extracted from <paramref name="shaperExpression"/>.
    /// Exposed as <c>internal</c> for unit testing without a live compilation context.
    /// </summary>
    internal static void PopulateNavigationIncludes(Expression shaperExpression, List<NavigationInclude> target)
        => target.AddRange(ExtractNavigationIncludes(shaperExpression));

    /// <summary>
    /// Extracts root-level <see cref="NavigationInclude"/> nodes from a shaper expression's
    /// <see cref="IncludeExpression"/> chain, in original Include order.
    /// Exposed as <c>internal</c> for unit testing.
    /// </summary>
    internal static List<NavigationInclude> ExtractNavigationIncludes(Expression shaperExpression)
    {
        var current = shaperExpression;
        var collected = new List<NavigationInclude>();

        while (current is IncludeExpression include)
        {
            // Both INavigation (FK-based) and ISkipNavigation (HasMany/WithMany) are recorded.
            // The EF Core shaper handles collection accumulation for both via the standard
            // SingleQueryResultCoordinator path — no custom population code is needed.
            //
            // Filter is always null here: by the time VisitShapedQuery runs, any filter
            // lambda from a filtered include (.Include(b => b.Posts.Where(...))) has already
            // been translated into a SQL predicate inside the SelectExpression and is no
            // longer recoverable as a LambdaExpression from IncludeExpression.NavigationExpression.
            // Filtered includes must be detected by inspecting RelationalCollectionShaperExpression
            // or the inner SelectExpression's WHERE clause rather than relying on Filter here.
            if (include.Navigation is INavigation nav)
                collected.Add(new NavigationInclude(nav, null, ExtractChildren(include.NavigationExpression)));
            else if (include.Navigation is ISkipNavigation skipNav)
                collected.Add(new NavigationInclude(skipNav, null, ExtractChildren(include.NavigationExpression)));

            current = include.EntityExpression;
        }

        // IncludeExpressions are chained outermost-first, so traversal builds the list in
        // reverse Include order. One Reverse() restores original order — O(n) vs O(n²) Insert(0).
        collected.Reverse();
        return collected;
    }

    // Extracts ThenInclude children from the NavigationExpression of a single IncludeExpression.
    // Collection navigations wrap their inner shaper in RelationalCollectionShaperExpression;
    // reference navigations embed ThenInclude nodes directly as a nested IncludeExpression.
    private static List<NavigationInclude> ExtractChildren(Expression navigationExpression)
    {
        if (navigationExpression is RelationalCollectionShaperExpression collectionShaper)
            return ExtractNavigationIncludes(collectionShaper.InnerShaper);

        return ExtractNavigationIncludes(navigationExpression);
    }

    /// <inheritdoc />
    [Experimental("EF9100")]
    protected override Expression VisitShapedQuery(ShapedQueryExpression shapedQueryExpression)
    {
        // The per-query options a .ConsistentWith(...)/.WithScanConsistency(...) call recorded while
        // the query was translated -- see CouchbaseQueryExecutionOptions. Null if neither was called.
        var executionOptions = CouchbaseQueryExecutionOptions.Find(QueryCompilationContext);
        var consistentWithParameterName = executionOptions?.ConsistentWithParameterName;
        var scanConsistency = executionOptions?.ScanConsistency;

        CollectNavigationIncludes(shapedQueryExpression.ShaperExpression);

        var selectExpression = (SelectExpression)shapedQueryExpression.QueryExpression;

        VerifyNoClientConstant(shapedQueryExpression.ShaperExpression);
        var querySplittingBehavior = ((RelationalQueryCompilationContext)QueryCompilationContext).QuerySplittingBehavior;
        var splitQuery = querySplittingBehavior == QuerySplittingBehavior.SplitQuery;
        var collectionCount = 0;

        if (shapedQueryExpression.ShaperExpression is RelationalGroupByResultExpression relationalGroupByResultExpression)
        {
            var elementSelector = new ShaperProcessingExpressionVisitor(this, selectExpression, _tags, splitQuery, indexMap: false)
                .ProcessRelationalGroupingResult(
                    relationalGroupByResultExpression,
                    out var relationalCommandResolver,
                    out var readerColumns,
                    out var keySelector,
                    out var keyIdentifier,
                    out var relatedDataLoaders,
                    ref collectionCount);

            if (querySplittingBehavior == null
                && collectionCount > 1)
            {
                QueryCompilationContext.Logger.MultipleCollectionIncludeWarning();
            }

            var readerColumnsExpression = CreateReaderColumnsExpression(readerColumns, Dependencies.LiftableConstantFactory);

            return Expression.Call(
                CreateGroupBySingleQueryingEnumerableMethodInfo.MakeGenericMethod(keySelector.ReturnType, elementSelector.ReturnType),
                Expression.Convert(QueryCompilationContext.QueryContextParameter, typeof(RelationalQueryContext)),
                relationalCommandResolver,
                readerColumnsExpression,
                keySelector,
                keyIdentifier,
                Dependencies.LiftableConstantFactory.CreateLiftableConstant(
                    relationalGroupByResultExpression.KeyIdentifierValueComparers.Select(x => (Func<object, object, bool>)x.Equals)
                        .ToArray(),
#pragma warning disable EF9100
                    Expression.Lambda<Func<MaterializerLiftableConstantContext, object>>(
#pragma warning restore EF9100
                        Expression.NewArrayInit(
                            typeof(Func<object, object, bool>),
                            relationalGroupByResultExpression.KeyIdentifierValueComparers.Select(vc => vc.ObjectEqualsExpression)),

#pragma warning disable EF9100
                        Expression.Parameter(typeof(MaterializerLiftableConstantContext), "_")),
#pragma warning restore EF9100

                    "keyIdentifierValueComparers",
                    typeof(Func<object, object, bool>[])),
                elementSelector,
                Expression.Constant(_contextType),
                Expression.Constant(QueryCompilationContext.QueryTrackingBehavior == QueryTrackingBehavior.NoTrackingWithIdentityResolution),
                Expression.Constant(_detailedErrorsEnabled),
                Expression.Constant(_threadSafetyChecksEnabled));
        }
        else
        {
            // A FromSql query over an entity type is read like every other entity query: each column
            // by its name in the model, through the provider's own reader, so the model (field
            // names, value converters, shadow properties, complex and owned values) decides how the
            // entity is materialized. Only a FromSql query into another type is deserialized
            // directly into that type, with the cluster's serializer.
            var nonComposedFromSql = selectExpression.IsNonComposedFromSql()
                && QueryCompilationContext.Model.FindEntityType(shapedQueryExpression.ShaperExpression.Type) == null;
            var shaper = new ShaperProcessingExpressionVisitor(this, selectExpression, _tags, splitQuery, nonComposedFromSql)
                .ProcessShaper(
                    shapedQueryExpression.ShaperExpression, out var relationalCommandResolver, out var readerColumns,
                    out var relatedDataLoaders, ref collectionCount);

            if (querySplittingBehavior == null
                && collectionCount > 1)
            {
                QueryCompilationContext.Logger.MultipleCollectionIncludeWarning();
            }

            var readerColumnsExpression = CreateReaderColumnsExpression(readerColumns, Dependencies.LiftableConstantFactory);
            var consistentWithParameterNameExpression = Expression.Constant(consistentWithParameterName, typeof(string));
            var scanConsistencyExpression = Expression.Constant(scanConsistency, typeof(QueryScanConsistency?));

            if (nonComposedFromSql)
            {
                return Expression.Call(
                    CreateFromSqlQueryingEnumerableMethodInfo.MakeGenericMethod(shaper.ReturnType),
                    Expression.Convert(QueryCompilationContext.QueryContextParameter, typeof(RelationalQueryContext)),
                    relationalCommandResolver,
                    readerColumnsExpression,
                    Dependencies.LiftableConstantFactory.CreateLiftableConstant(
                        selectExpression.Projection.Select(pe => ((ColumnExpression)pe.Expression).Name).ToArray(),
#pragma warning disable EF9100
                        Expression.Lambda<Func<MaterializerLiftableConstantContext, object>>(
#pragma warning restore EF9100
                            Expression.NewArrayInit(
                                typeof(string),
                                selectExpression.Projection.Select(pe => Expression.Constant(((ColumnExpression)pe.Expression).Name, typeof(string)))),
#pragma warning disable EF9100
                            Expression.Parameter(typeof(MaterializerLiftableConstantContext), "_")),
#pragma warning restore EF9100
                        "columnNames",
                        typeof(string[])),
                    shaper,
                    Expression.Constant(_contextType),
                    Expression.Constant(QueryCompilationContext.QueryTrackingBehavior == QueryTrackingBehavior.NoTrackingWithIdentityResolution),
                    Expression.Constant(_detailedErrorsEnabled),
                    Expression.Constant(_threadSafetyChecksEnabled),
                    Expression.Constant(_bucketProvider),
                    Expression.Constant(_couchbaseDbContextOptionsBuilder),
                    consistentWithParameterNameExpression,
                    scanConsistencyExpression);
            }

            // Build the per-ordinal N1QL response keys.  Aliases are made unique (see
            // CouchbaseProjectionAliases) so that a collection Include where the principal and
            // dependent share a property name (e.g. blogId / rating) maps each shaper ordinal to
            // a distinct JSON key instead of both reading the same colliding key.  The SQL
            // generator derives the same array from the same projection list, so the emitted
            // AS clauses and this array stay aligned.
            var uniqueAliases = CouchbaseProjectionAliases.ComputeUnique(selectExpression.Projection);
            var projectionAliasesExpression = CreateStringArrayLiftableConstant(uniqueAliases, "projectionAliases");

            return Expression.Call(
                CreateSingleQueryingEnumerableMethodInfo.MakeGenericMethod(shaper.ReturnType),
                Expression.Convert(QueryCompilationContext.QueryContextParameter, typeof(RelationalQueryContext)),
                relationalCommandResolver,
                readerColumnsExpression,
                projectionAliasesExpression,
                shaper,
                Expression.Constant(_contextType),
                Expression.Constant(QueryCompilationContext.QueryTrackingBehavior == QueryTrackingBehavior.NoTrackingWithIdentityResolution),
                Expression.Constant(QueryCompilationContext.QueryTrackingBehavior == QueryTrackingBehavior.TrackAll),
                Expression.Constant(_detailedErrorsEnabled),
                Expression.Constant(_threadSafetyChecksEnabled),
                Expression.Constant(_bucketProvider),
                Expression.Constant(_couchbaseDbContextOptionsBuilder),
                consistentWithParameterNameExpression,
                scanConsistencyExpression);
        }
    }

    /// <summary>
    /// Builds a liftable <c>string[]</c> constant for the compiled query — the same pattern used
    /// for <c>projectionAliases</c>.
    /// </summary>
    [Experimental("EF9100")]
    private Expression CreateStringArrayLiftableConstant(string[] values, string parameterName)
        => Dependencies.LiftableConstantFactory.CreateLiftableConstant(
            values,
#pragma warning disable EF9100
            Expression.Lambda<Func<MaterializerLiftableConstantContext, object>>(
#pragma warning restore EF9100
                Expression.NewArrayInit(
                    typeof(string),
                    values.Select(a => (Expression)Expression.Constant(a, typeof(string)))),
#pragma warning disable EF9100
                Expression.Parameter(typeof(MaterializerLiftableConstantContext), "_")),
#pragma warning restore EF9100
            parameterName,
            typeof(string[]));

    [Experimental("EF9100")]
    private static Expression CreateReaderColumnsExpression(
        IReadOnlyList<ReaderColumn?>? readerColumns,
        ILiftableConstantFactory liftableConstantFactory)
    {
        if (readerColumns is null)
        {
            return Expression.Constant(readerColumns, typeof(ReaderColumn?[]));
        }

#pragma warning disable EF9100
        var materializerLiftableConstantContextParameter = Expression.Parameter(typeof(MaterializerLiftableConstantContext));
#pragma warning restore EF9100
        var initializers = new List<Expression>();

        foreach (var readerColumn in readerColumns)
        {
            var currentReaderColumn = readerColumn;
            if (currentReaderColumn is null)
            {
                initializers.Add(Expression.Constant(null, typeof(ReaderColumn)));
                continue;
            }

            var propertyExpression = LiftableConstantExpressionHelpers.BuildMemberAccessForProperty(
                currentReaderColumn.Property,
                materializerLiftableConstantContextParameter);

            initializers.Add(
               Expression.New(
                    ReaderColumn.GetConstructor(currentReaderColumn.Type),
                    Expression.Constant(currentReaderColumn.IsNullable),
                    Expression.Constant(currentReaderColumn.Name, typeof(string)),
                    propertyExpression,
                    currentReaderColumn.GetFieldValueExpression));
        }

        var result = liftableConstantFactory.CreateLiftableConstant(
            readerColumns,
#pragma warning disable EF9100
            Expression.Lambda<Func<MaterializerLiftableConstantContext, object>>(
#pragma warning restore EF9100
                Expression.NewArrayInit(
                    typeof(ReaderColumn),
                    initializers),
                materializerLiftableConstantContextParameter),
            "readerColumns",
            typeof(ReaderColumn[]));

        return result;
    }

    private static readonly MethodInfo CreateGroupBySingleQueryingEnumerableMethodInfo
        = typeof(GroupBySingleQueryingEnumerable)
            .GetMethod(nameof(GroupBySingleQueryingEnumerable.Create))!;

    private static readonly MethodInfo CreateFromSqlQueryingEnumerableMethodInfo
        = typeof(CouchbaseFromSqlQueryingEnumerable)
            .GetMethod(nameof(CouchbaseFromSqlQueryingEnumerable.Create))!;

    private static readonly MethodInfo CreateSingleQueryingEnumerableMethodInfo
        = typeof(CouchbaseQueryEnumerable)
            .GetMethod(nameof(CouchbaseQueryEnumerable.Create))!;
}
