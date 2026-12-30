using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;

namespace Couchbase.EntityFrameworkCore.Metadata.Conventions;

/// <summary>
/// Maps every complex property of an entity type to a nested JSON object in the document (a complex
/// collection to an array), as if it were configured with <c>ComplexProperty(...).ToJson()</c>.
/// </summary>
/// <remarks>
/// A document stores a value object as a nested object, so the relational default, a flattened
/// column per property (<c>Address_Street</c>), is never used. The container field is named after
/// the complex property. An explicit <c>ToJson("name")</c> wins over this convention. Nested complex
/// properties need nothing: they are part of their container's JSON.
/// <para>
/// In a document a property's column name is its field name, so a column name configured on a
/// property inside a complex type (<c>HasColumnName</c>, or <c>[JsonPropertyName]</c> through
/// <see cref="JsonPropertyNameConvention"/>) becomes its field name within the nested object. EF Core
/// rejects a column name on a property stored in JSON. An explicit <c>HasJsonPropertyName</c> wins.
/// </para>
/// </remarks>
public class CouchbaseComplexJsonConvention : IComplexPropertyAddedConvention, IModelFinalizingConvention
{
    /// <inheritdoc />
    public void ProcessComplexPropertyAdded(
        IConventionComplexPropertyBuilder propertyBuilder,
        IConventionContext<IConventionComplexPropertyBuilder> context)
    {
        var complexProperty = propertyBuilder.Metadata;
        if (complexProperty.DeclaringType is not IConventionEntityType)
        {
            return;
        }

        complexProperty.ComplexType.SetContainerColumnName(complexProperty.Name);
    }

    /// <inheritdoc />
    public void ProcessModelFinalizing(IConventionModelBuilder modelBuilder, IConventionContext<IConventionModelBuilder> context)
    {
        foreach (var entityType in modelBuilder.Metadata.GetEntityTypes())
        {
            foreach (var complexProperty in entityType.GetDeclaredComplexProperties())
            {
                MoveColumnNamesToJsonPropertyNames(complexProperty.ComplexType);
            }
        }
    }

    private static void MoveColumnNamesToJsonPropertyNames(IConventionComplexType complexType)
    {
        if (!complexType.IsMappedToJson())
        {
            return;
        }

        foreach (var property in complexType.GetDeclaredProperties())
        {
            if (property.FindAnnotation(RelationalAnnotationNames.ColumnName)?.Value is not string columnName)
            {
                continue;
            }

            property.RemoveAnnotation(RelationalAnnotationNames.ColumnName);
            if (property.FindAnnotation(RelationalAnnotationNames.JsonPropertyName) == null)
            {
                property.Builder.HasJsonPropertyName(columnName);
            }
        }

        foreach (var nested in complexType.GetDeclaredComplexProperties())
        {
            MoveColumnNamesToJsonPropertyNames(nested.ComplexType);
        }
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
