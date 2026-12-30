using System.Data.Common;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore.Storage;

namespace Couchbase.EntityFrameworkCore.Storage.Internal;

/// <summary>
/// The type mapping of a JSON container: the document field that holds a complex type (or an owned
/// type mapped with <c>ToJson()</c>) as a nested object, or a complex collection as an array.
/// </summary>
/// <remarks>
/// EF Core's JSON shaper reads a container through <see cref="GetDataReaderMethod"/> and expects a
/// <see cref="Stream"/> of UTF-8 JSON. <see cref="CouchbaseDbDataReader{T}"/> returns an object or
/// array field's raw JSON text from <c>GetString</c>, so the text is wrapped in a
/// <see cref="MemoryStream"/>, as the SQLite provider does.
/// </remarks>
public class CouchbaseJsonTypeMapping : JsonTypeMapping
{
    private static readonly MethodInfo GetStringMethod
        = typeof(DbDataReader).GetRuntimeMethod(nameof(DbDataReader.GetString), [typeof(int)])!;

    private static readonly PropertyInfo Utf8Property
        = typeof(Encoding).GetProperty(nameof(Encoding.UTF8))!;

    private static readonly MethodInfo GetBytesMethod
        = typeof(Encoding).GetMethod(nameof(Encoding.GetBytes), [typeof(string)])!;

    private static readonly ConstructorInfo MemoryStreamConstructor
        = typeof(MemoryStream).GetConstructor([typeof(byte[])])!;

    /// <summary>The default mapping: a nested JSON object field.</summary>
    public static CouchbaseJsonTypeMapping Default { get; } = new("OBJECT");

    /// <summary>Creates a mapping with the given store type.</summary>
    public CouchbaseJsonTypeMapping(string storeType)
        : base(storeType, typeof(JsonTypePlaceholder), dbType: null)
    {
    }

    /// <summary>Creates a mapping from the given parameters.</summary>
    protected CouchbaseJsonTypeMapping(RelationalTypeMappingParameters parameters)
        : base(parameters)
    {
    }

    /// <inheritdoc />
    public override MethodInfo GetDataReaderMethod() => GetStringMethod;

    /// <inheritdoc />
    public override Expression CustomizeDataReaderExpression(Expression expression)
        => Expression.New(
            MemoryStreamConstructor,
            Expression.Call(Expression.Property(null, Utf8Property), GetBytesMethod, expression));

    /// <summary>JSON text is already a valid SQL++ literal: an object or array constructor.</summary>
    protected override string GenerateNonNullSqlLiteral(object value)
        => value as string ?? JsonSerializer.Serialize(value);

    /// <inheritdoc />
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters)
        => new CouchbaseJsonTypeMapping(parameters);
}

/* ************************************************************
 *
 *    @author Couchbase <info@couchbase.com>
 *    @copyright 2026 Couchbase, Inc.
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
