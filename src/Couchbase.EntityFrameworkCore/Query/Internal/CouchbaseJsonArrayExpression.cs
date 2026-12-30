using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

namespace Couchbase.EntityFrameworkCore.Query.Internal;

/// <summary>
/// A JSON collection inside a document (an owned or complex collection stored as nested JSON),
/// expanded into one row per element so that LINQ operators can query it: the provider's
/// counterpart of SQL Server's <c>OPENJSON</c> and SQLite's <c>json_each</c>.
/// </summary>
/// <remarks>
/// Rendered as <c>ARRAY OBJECT_ADD(v, "__ordinal", i) FOR i:v IN &lt;json&gt;&lt;path&gt; END AS alias</c>:
/// each row is the element itself, so its fields are plain columns of the alias
/// (<c>alias.Kind</c>), with its position in the array added as <see cref="OrdinalColumnName"/>,
/// which keeps the array's order and identifies the element. (<c>UNNEST ... AT</c> would give the
/// position too, but the query service rejects it.)
/// </remarks>
public class CouchbaseJsonArrayExpression : TableExpressionBase
{
    /// <summary>The column holding each element's position in the array, counting from 0.</summary>
    public const string OrdinalColumnName = "__ordinal";

    private static ConstructorInfo? _quotingConstructor;

    public CouchbaseJsonArrayExpression(string alias, SqlExpression jsonExpression, IReadOnlyList<PathSegment> path)
        : this(alias, jsonExpression, path, annotations: null)
    {
    }

    private CouchbaseJsonArrayExpression(
        string alias, SqlExpression jsonExpression, IReadOnlyList<PathSegment> path, IReadOnlyDictionary<string, IAnnotation>? annotations)
        : base(alias, annotations)
    {
        JsonExpression = jsonExpression;
        Path = path;
    }

    /// <summary>The JSON container column the collection is in.</summary>
    public virtual SqlExpression JsonExpression { get; }

    /// <summary>The path from the container to the collection; empty when the container is the collection.</summary>
    public virtual IReadOnlyList<PathSegment> Path { get; }

    protected override Expression VisitChildren(ExpressionVisitor visitor)
    {
        var jsonExpression = (SqlExpression)visitor.Visit(JsonExpression);
        var path = Path.Select(s => s.ArrayIndex is { } index ? new PathSegment((SqlExpression)visitor.Visit(index)) : s).ToList();
        return Update(jsonExpression, path);
    }

    public virtual CouchbaseJsonArrayExpression Update(SqlExpression jsonExpression, IReadOnlyList<PathSegment> path)
        => jsonExpression == JsonExpression && path.SequenceEqual(Path)
            ? this
            : new CouchbaseJsonArrayExpression(Alias!, jsonExpression, path);

    public override TableExpressionBase Clone(string? alias, ExpressionVisitor cloningExpressionVisitor)
    {
        var clone = new CouchbaseJsonArrayExpression(
            alias!,
            (SqlExpression)cloningExpressionVisitor.Visit(JsonExpression),
            Path.Select(s => s.ArrayIndex is { } index ? new PathSegment((SqlExpression)cloningExpressionVisitor.Visit(index)) : s).ToList());
        foreach (var annotation in GetAnnotations())
        {
            clone.AddAnnotation(annotation.Name, annotation.Value);
        }

        return clone;
    }

    public override CouchbaseJsonArrayExpression WithAlias(string newAlias)
        => new(newAlias, JsonExpression, Path);

    protected override TableExpressionBase WithAnnotations(IReadOnlyDictionary<string, IAnnotation> annotations)
        => new CouchbaseJsonArrayExpression(Alias!, JsonExpression, Path, annotations);

    public override Expression Quote()
        => Expression.New(
            _quotingConstructor ??= typeof(CouchbaseJsonArrayExpression).GetConstructor(
                [typeof(string), typeof(SqlExpression), typeof(IReadOnlyList<PathSegment>)])!,
            Expression.Constant(Alias, typeof(string)),
            JsonExpression.Quote(),
            Expression.NewArrayInit(typeof(PathSegment), Path.Select(s => s.Quote())));

    protected override void Print(ExpressionPrinter expressionPrinter)
    {
        expressionPrinter.Append("ARRAY_ELEMENTS(");
        expressionPrinter.Visit(JsonExpression);
        foreach (var segment in Path)
        {
            expressionPrinter.Append(segment.PropertyName is { } name ? "." + name : "[...]");
        }

        expressionPrinter.Append(") AS ").Append(Alias!);
        PrintAnnotations(expressionPrinter);
    }

    public override bool Equals(object? obj)
        => ReferenceEquals(this, obj)
            || (obj is CouchbaseJsonArrayExpression other
                && base.Equals(other)
                && JsonExpression.Equals(other.JsonExpression)
                && Path.SequenceEqual(other.Path));

    public override int GetHashCode()
        => HashCode.Combine(base.GetHashCode(), JsonExpression, Path.Count);
}


