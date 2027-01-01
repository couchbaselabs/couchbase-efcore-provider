using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

namespace Couchbase.EntityFrameworkCore.Metadata;

/// <summary>
/// The document field that holds a complex type or an owned type stored as nested JSON.
/// </summary>
/// <remarks>
/// The field is normally the container column EF Core maps the type to. EF Core's relational model,
/// though, cannot hold two containers of one name in one table, and a TPH hierarchy whose sibling
/// types each declare a complex property or owned navigation of the same name (<c>Mother.Culture</c>
/// and <c>Father.Culture</c>) needs exactly that: each document has its own <c>Culture</c> field. Such
/// a container gets a unique column name in the model, and <see cref="Annotation"/> keeps its field
/// name, which the save path writes and the SQL generator reads.
/// </remarks>
public static class CouchbaseJsonFieldNames
{
    /// <summary>The annotation on a container type whose field name differs from its container column.</summary>
    public const string Annotation = "Couchbase:JsonFieldName";

    /// <summary>The document field a complex type or top-level owned type stored as JSON is written to.</summary>
    public static string GetFieldName(IReadOnlyTypeBase containerType)
        => containerType.FindAnnotation(Annotation)?.Value as string
            ?? containerType.GetContainerColumnName()
            ?? containerType switch
            {
                IReadOnlyComplexType complexType => complexType.ComplexProperty.Name,
                IReadOnlyEntityType entityType => entityType.FindOwnership()?.PrincipalToDependent?.Name ?? entityType.ShortName(),
                _ => containerType.ShortName()
            };

    /// <summary>
    /// The document field of a JSON container column whose name in the model differs from it, or
    /// null for any other column.
    /// </summary>
    public static string? FindRenamedField(ColumnExpression column)
    {
        if (column.Column is not { } storeColumn)
        {
            return null;
        }

        foreach (var type in storeColumn.Table.EntityTypeMappings.Select(m => m.TypeBase)
                     .Concat(storeColumn.Table.ComplexTypeMappings.Select(m => m.TypeBase)))
        {
            if (type.FindAnnotation(Annotation)?.Value is string fieldName
                && type.GetContainerColumnName() == column.Name)
            {
                return fieldName;
            }
        }

        return null;
    }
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
