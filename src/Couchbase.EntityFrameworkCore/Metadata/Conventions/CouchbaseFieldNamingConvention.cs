using System.Text.Json;
using Couchbase.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;

namespace Couchbase.EntityFrameworkCore.Metadata.Conventions;

/// <summary>
/// Applies the configured <c>FieldNamingPolicy</c> (for example camelCase) to every document field
/// name in the model: an entity's own fields, its JSON containers (complex properties and owned
/// navigations), and the fields inside them at every depth.
/// </summary>
/// <remarks>
/// The policy is applied in the model, so the save path, the SQL and the reader all read the same
/// names from it. A name configured explicitly (<c>HasColumnName</c>, <c>HasJsonPropertyName</c>,
/// <c>ToJson("name")</c>, or <c>[JsonPropertyName]</c>) is kept as written. Fields that are not in
/// the document body (<c>[CouchbaseMeta]</c> properties) are left alone. Without a policy, field
/// names are the EF Core property and navigation names.
/// </remarks>
public class CouchbaseFieldNamingConvention(JsonNamingPolicy policy) : IModelFinalizingConvention
{
    /// <inheritdoc />
    public void ProcessModelFinalizing(IConventionModelBuilder modelBuilder, IConventionContext<IConventionModelBuilder> context)
    {
        foreach (var entityType in modelBuilder.Metadata.GetEntityTypes())
        {
            if (entityType.IsMappedToJson())
            {
                NameJsonType(entityType);
                if (entityType.FindOwnership() is { } ownership && !ownership.PrincipalEntityType.IsOwned())
                {
                    NameContainer(entityType, ownership.PrincipalToDependent?.Name);
                }
                else if (!IsExplicit(entityType.GetJsonPropertyNameConfigurationSource()))
                {
                    // A nested owned navigation's field within its parent's JSON.
                    entityType.SetJsonPropertyName(Convert(entityType.FindOwnership()?.PrincipalToDependent?.Name ?? entityType.ShortName()));
                }

                continue;
            }

            foreach (var property in entityType.GetDeclaredProperties())
            {
                if (property.FindAnnotation(CouchbaseMetaAnnotationNames.MetaField) != null
                    || IsExplicit(property.GetColumnNameConfigurationSource()))
                {
                    continue;
                }

                property.Builder.HasColumnName(Convert(property.Name));
            }

            foreach (var complexProperty in entityType.GetDeclaredComplexProperties())
            {
                NameContainer(complexProperty.ComplexType, complexProperty.Name);
                NameJsonType(complexProperty.ComplexType);
            }
        }
    }

    private void NameContainer(IConventionTypeBase containerType, string? name)
    {
        var source = containerType.FindAnnotation(RelationalAnnotationNames.ContainerColumnName)?.GetConfigurationSource();
        if (name == null || IsExplicit(source))
        {
            return;
        }

        containerType.SetAnnotation(RelationalAnnotationNames.ContainerColumnName, Convert(name));
    }

    /// <summary>Names the fields of a type stored in JSON, and of the complex types nested in it.</summary>
    private void NameJsonType(IConventionTypeBase type)
    {
        foreach (var property in type.GetDeclaredProperties())
        {
            if (property.IsKey()
                || property.FindAnnotation(RelationalAnnotationNames.ColumnName) != null
                || IsExplicit(property.GetJsonPropertyNameConfigurationSource()))
            {
                // A key is not stored in JSON; a column name becomes the field name (see
                // CouchbaseJsonMappingConvention), as does an explicit JSON property name.
                continue;
            }

            property.Builder.HasJsonPropertyName(Convert(property.Name));
        }

        foreach (var complexProperty in type.GetDeclaredComplexProperties())
        {
            if (!IsExplicit(complexProperty.GetJsonPropertyNameConfigurationSource()))
            {
                complexProperty.SetJsonPropertyName(Convert(complexProperty.Name));
            }

            NameJsonType(complexProperty.ComplexType);
        }
    }

    private string Convert(string name) => policy.ConvertName(name);

    // Configured by the application (fluent API or attribute), as opposed to by a convention.
    private static bool IsExplicit(ConfigurationSource? source)
        => source is ConfigurationSource.Explicit or ConfigurationSource.DataAnnotation;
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
