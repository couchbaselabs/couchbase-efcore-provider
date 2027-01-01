using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;

namespace Couchbase.EntityFrameworkCore.Metadata.Conventions;

/// <summary>
/// Maps every complex property and every owned navigation of an entity type to a nested JSON value
/// in the document (a collection to an array), as if it were configured with <c>ToJson()</c>.
/// </summary>
/// <remarks>
/// A document stores nested data as nested JSON, so the relational defaults, a flattened column per
/// property (<c>Address_Street</c>) or a separate table, are never used. The container field is named
/// after the complex property or owned navigation, and an explicit <c>ToJson("name")</c> wins over
/// this convention. Nested complex properties and nested owned navigations need nothing: they are
/// part of their container's JSON.
/// <para>
/// Setting the container on an owned collection also lets EF Core's key discovery give its items
/// their JSON ordinal key, in place of a key of their own.
/// </para>
/// <para>
/// In a document a property's column name is its field name, so a column name configured on a
/// property stored in JSON (<c>HasColumnName</c>, or <c>[JsonPropertyName]</c> through
/// <see cref="JsonPropertyNameConvention"/>) becomes its field name within the nested object. EF Core
/// rejects a column name on a property stored in JSON. An explicit <c>HasJsonPropertyName</c> wins.
/// </para>
/// </remarks>
public class CouchbaseJsonMappingConvention :
    IComplexPropertyAddedConvention,
    IForeignKeyOwnershipChangedConvention,
    INavigationAddedConvention,
    IModelFinalizingConvention
{
    /// <inheritdoc />
    public void ProcessComplexPropertyAdded(
        IConventionComplexPropertyBuilder propertyBuilder,
        IConventionContext<IConventionComplexPropertyBuilder> context)
    {
        var complexProperty = propertyBuilder.Metadata;
        if (complexProperty.DeclaringType is not IConventionEntityType declaringEntityType
            || declaringEntityType.IsMappedToJson())
        {
            // A complex property of a complex type, or of an owned type stored as JSON, is part of
            // its container's JSON.
            return;
        }

        complexProperty.ComplexType.SetContainerColumnName(complexProperty.Name);
    }

    /// <inheritdoc />
    public void ProcessForeignKeyOwnershipChanged(
        IConventionForeignKeyBuilder relationshipBuilder,
        IConventionContext<bool?> context)
        => MapOwnedTypeToJson(relationshipBuilder.Metadata);

    /// <inheritdoc />
    public void ProcessNavigationAdded(
        IConventionNavigationBuilder navigationBuilder,
        IConventionContext<IConventionNavigationBuilder> context)
        => MapOwnedTypeToJson(navigationBuilder.Metadata.ForeignKey);

    /// <inheritdoc />
    public void ProcessModelFinalizing(IConventionModelBuilder modelBuilder, IConventionContext<IConventionModelBuilder> context)
    {
        var model = modelBuilder.Metadata;
        foreach (var entityType in model.GetEntityTypes().ToList())
        {
            if (entityType.FindOwnership() is { } ownership)
            {
                MapOwnedTypeToJson(ownership);
            }
        }

        foreach (var entityType in model.GetEntityTypes())
        {
            if (entityType.IsMappedToJson())
            {
                RemoveContainersInsideJson(entityType);
                MoveColumnNamesToJsonPropertyNames(entityType);
            }

            foreach (var complexProperty in entityType.GetDeclaredComplexProperties())
            {
                if (complexProperty.ComplexType.IsMappedToJson())
                {
                    MoveColumnNamesToJsonPropertyNames(complexProperty.ComplexType);
                }
            }
        }

        SeparateSharedContainers(model);
    }

    /// <summary>
    /// Maps an owned type owned by an entity that is not itself owned (the top of an aggregate's owned
    /// data) to a JSON container named after its navigation. Owned types further down are part of
    /// that container.
    /// </summary>
    private static void MapOwnedTypeToJson(IConventionForeignKey foreignKey)
    {
        if (!foreignKey.IsOwnership
            || foreignKey.PrincipalToDependent is not { } navigation
            || foreignKey.PrincipalEntityType.IsOwned()
            || foreignKey.DeclaringEntityType.FindOwnership() != foreignKey
            || foreignKey.DeclaringEntityType.GetContainerColumnName() != null)
        {
            return;
        }

        foreignKey.DeclaringEntityType.Builder.HasAnnotation(RelationalAnnotationNames.ContainerColumnName, navigation.Name);
    }

    /// <summary>
    /// TPH sibling types that each declare a complex property or owned navigation of the same name
    /// (<c>Mother.Culture</c>, <c>Father.Culture</c>) store it in the same field of their own
    /// documents, but EF Core's relational model cannot hold two containers of one name in one table.
    /// Every container after the first gets a unique column name, and keeps the field name in
    /// <see cref="CouchbaseJsonFieldNames.Annotation"/>.
    /// </summary>
    private static void SeparateSharedContainers(IConventionModel model)
    {
        foreach (var table in model.GetEntityTypes()
                     .Where(e => !e.IsOwned() && e.GetTableName() != null)
                     .GroupBy(e => e.GetTableName()))
        {
            var containers = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entityType in table)
            {
                foreach (var containerType in TopLevelJsonTypes(entityType))
                {
                    var container = containerType.GetContainerColumnName();
                    if (container == null || containers.Add(container))
                    {
                        continue;
                    }

                    var unique = container + "_" + entityType.ShortName();
                    for (var i = 0; !containers.Add(unique); i++)
                    {
                        unique = container + "_" + entityType.ShortName() + i;
                    }

                    containerType.SetContainerColumnName(unique);
                    containerType.SetAnnotation(CouchbaseJsonFieldNames.Annotation, container);
                }
            }
        }
    }

    /// <summary>The JSON containers an entity type declares: its complex properties and owned navigations.</summary>
    private static IEnumerable<IConventionTypeBase> TopLevelJsonTypes(IConventionEntityType entityType)
    {
        foreach (var complexProperty in entityType.GetDeclaredComplexProperties())
        {
            yield return complexProperty.ComplexType;
        }

        foreach (var navigation in entityType.GetDeclaredNavigations())
        {
            if (navigation.ForeignKey.IsOwnership && !navigation.IsOnDependent)
            {
                yield return navigation.TargetEntityType;
            }
        }
    }

    /// <summary>
    /// A complex property of an owned type stored as JSON is a nested object of that JSON, not a
    /// container of its own. <see cref="ProcessComplexPropertyAdded"/> makes it a container when the
    /// owned type is not yet mapped to JSON at the time, which is common: complex properties are often
    /// discovered (or configured through <c>ConfigureConventions</c>) before ownership is. A container
    /// the application configured explicitly is kept.
    /// </summary>
    private static void RemoveContainersInsideJson(IConventionEntityType ownedType)
    {
        foreach (var complexProperty in ownedType.GetDeclaredComplexProperties())
        {
            var complexType = complexProperty.ComplexType;
            if (complexType.FindAnnotation(RelationalAnnotationNames.ContainerColumnName) is { } container
                && container.GetConfigurationSource() == ConfigurationSource.Convention)
            {
                complexType.RemoveAnnotation(RelationalAnnotationNames.ContainerColumnName);
            }
        }
    }

    private static void MoveColumnNamesToJsonPropertyNames(IConventionTypeBase type)
    {
        foreach (var property in type.GetDeclaredProperties())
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

        foreach (var nested in type.GetDeclaredComplexProperties())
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
