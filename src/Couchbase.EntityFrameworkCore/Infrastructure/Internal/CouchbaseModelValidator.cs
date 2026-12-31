using Couchbase.EntityFrameworkCore.Diagnostics.Internal;
using System.Reflection;
using System.Text.Json;
using Couchbase.EntityFrameworkCore.ValueGeneration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;

namespace Couchbase.EntityFrameworkCore.Infrastructure.Internal;

public class CouchbaseModelValidator : RelationalModelValidator
{
    public CouchbaseModelValidator(ModelValidatorDependencies dependencies,
        RelationalModelValidatorDependencies relationalDependencies) : base(dependencies, relationalDependencies)
    {
    }

    public override void Validate(IModel model, IDiagnosticsLogger<DbLoggerCategory.Model.Validation> logger)
    {
        ValidateNoTablePerType(model);
        base.Validate(model, logger);
        ValidateSequenceTypes(model);
        WarnOnJsonConverterAttributes(model, logger);
        ValidateNestedFieldNames(model, logger);
    }

    /// <summary>
    /// Naming rules that a naming convention may have applied to the root fields, in the order they
    /// are suggested when several fit. Each name is how the error message names the matching
    /// <c>FieldNamingPolicy</c>.
    /// </summary>
    private static readonly (string Policy, Func<string, string> Rename)[] NamingRules =
    [
        ("a single shared instance of a JsonNamingPolicy whose ConvertName returns name.ToLowerInvariant()", static n => n.ToLowerInvariant()),
        ("JsonNamingPolicy.SnakeCaseLower", JsonNamingPolicy.SnakeCaseLower.ConvertName),
        ("JsonNamingPolicy.CamelCase", JsonNamingPolicy.CamelCase.ConvertName),
        ("a single shared instance of a JsonNamingPolicy whose ConvertName returns name.ToUpperInvariant()", static n => n.ToUpperInvariant()),
        ("JsonNamingPolicy.SnakeCaseUpper", JsonNamingPolicy.SnakeCaseUpper.ConvertName),
        ("JsonNamingPolicy.KebabCaseLower", JsonNamingPolicy.KebabCaseLower.ConvertName),
        ("JsonNamingPolicy.KebabCaseUpper", JsonNamingPolicy.KebabCaseUpper.ConvertName),
    ];

    /// <summary>
    /// A naming convention that renames relational columns (EFCore.NamingConventions, or an
    /// application's own) renames the fields at the root of a document but not the fields inside its
    /// nested JSON, which EF Core does not treat as columns. In a document every field is JSON, so the
    /// application means every field, and the nested ones would not be found: reads would return
    /// default values and filters would match nothing. Fail instead (the event throws by default).
    /// </summary>
    /// <remarks>
    /// A root field counts as renamed by a naming convention when a convention gave it a column name
    /// that differs from the property name only in case and separators. The rules that produce every
    /// such name tell which nested names the convention would have changed; a nested property counts
    /// when it has no field name of its own and every such rule would rename it. The check needs the
    /// configuration sources of the model's annotations, which a compiled model does not keep.
    /// </remarks>
    private static void ValidateNestedFieldNames(IModel model, IDiagnosticsLogger<DbLoggerCategory.Model.Validation> logger)
    {
        var renamed = new List<(string Path, string Property, string Field)>();
        foreach (var entityType in model.GetEntityTypes().Where(e => !e.IsOwned()))
        {
            foreach (var property in entityType.GetDeclaredProperties())
            {
                if (property.FindAnnotation(RelationalAnnotationNames.ColumnName) is IConventionAnnotation
                    {
                        Value: string field
                    } annotation
                    && annotation.GetConfigurationSource() == ConfigurationSource.Convention
                    && field != property.Name
                    && WithoutCaseAndSeparators(field) == WithoutCaseAndSeparators(property.Name))
                {
                    renamed.Add(($"{entityType.DisplayName()}.{property.Name}", property.Name, field));
                }
            }
        }

        if (renamed.Count == 0)
        {
            return;
        }

        var rules = NamingRules.Where(r => renamed.All(p => r.Rename(p.Property) == p.Field)).ToList();
        var nested = new List<string>();
        foreach (var entityType in model.GetEntityTypes())
        {
            if (entityType.IsMappedToJson())
            {
                Collect(entityType, OwnedPath(entityType));
            }
            else
            {
                foreach (var complexProperty in entityType.GetDeclaredComplexProperties())
                {
                    if (complexProperty.ComplexType.IsMappedToJson())
                    {
                        Collect(complexProperty.ComplexType, $"{entityType.DisplayName()}.{complexProperty.Name}");
                    }
                }
            }
        }

        if (nested.Count == 0)
        {
            return;
        }

        // The longest name shows the rule best ('Id' as 'id' fits nearly every rule).
        var example = renamed.MaxBy(p => p.Property.Length);
        logger.NestedFieldNamesNotRenamedWarning(
            $"'{example.Path}' as '{example.Field}'",
            string.Join(", ", nested.Take(10).Select(n => $"'{n}'")) + (nested.Count > 10 ? $" and {nested.Count - 10} more" : ""),
            rules.Count > 0 ? $" (here {rules[0].Policy})" : "");

        void Collect(ITypeBase type, string path)
        {
            foreach (var property in type.GetDeclaredProperties())
            {
                if (property.IsKey()
                    || property.IsForeignKey()
                    || property.FindAnnotation(RelationalAnnotationNames.JsonPropertyName) != null
                    || property.FindAnnotation(RelationalAnnotationNames.ColumnName) != null
                    || (rules.Count > 0 && rules.Any(r => r.Rename(property.Name) == property.Name)))
                {
                    continue;
                }

                nested.Add($"{path}.{property.Name}");
            }

            foreach (var complexProperty in type.GetDeclaredComplexProperties())
            {
                Collect(complexProperty.ComplexType, $"{path}.{complexProperty.Name}");
            }
        }
    }

    /// <summary>An owned type's path from its aggregate root, such as <c>Airport.Geo</c>.</summary>
    private static string OwnedPath(IEntityType entityType)
        => entityType.FindOwnership() is { PrincipalToDependent: { } navigation } ownership
            ? $"{OwnedPath(ownership.PrincipalEntityType)}.{navigation.Name}"
            : entityType.DisplayName();

    private static string WithoutCaseAndSeparators(string name)
        => name.Replace("_", "").Replace("-", "").ToLowerInvariant();

    private static readonly string[] JsonConverterAttributes =
        ["System.Text.Json.Serialization.JsonConverterAttribute", "Newtonsoft.Json.JsonConverterAttribute"];

    /// <summary>
    /// The provider writes and reads documents itself, from the model, so a JSON serializer's
    /// <c>[JsonConverter]</c> on a property (of an entity, owned or complex type) has no effect.
    /// Warn rather than ignore it silently: the application expects it to shape the stored value.
    /// </summary>
    private static void WarnOnJsonConverterAttributes(IModel model, IDiagnosticsLogger<DbLoggerCategory.Model.Validation> logger)
    {
        foreach (var entityType in model.GetEntityTypes())
        {
            Warn(entityType);
        }

        void Warn(ITypeBase type)
        {
            foreach (var property in type.GetDeclaredProperties())
            {
                if ((property.PropertyInfo ?? (MemberInfo?)property.FieldInfo) is not { } member)
                {
                    continue;
                }

                foreach (var attribute in member.GetCustomAttributes(inherit: true))
                {
                    var name = attribute.GetType().FullName;
                    if (name != null && JsonConverterAttributes.Contains(name))
                    {
                        logger.JsonConverterAttributeIgnoredWarning($"{type.DisplayName()}.{property.Name}", "[" + name + "]");
                    }
                }
            }

            foreach (var complexProperty in type.GetDeclaredComplexProperties())
            {
                Warn(complexProperty.ComplexType);
            }
        }
    }

    /// <summary>
    /// The provider does not support TPT. A TPT query joins the base type's collection to the
    /// derived type's collection, but the save path writes each entity as one document in its own
    /// type's collection. So the base collection stays empty and the queries find nothing.
    /// </summary>
    private static void ValidateNoTablePerType(IModel model)
    {
        foreach (var root in model.GetEntityTypes().Where(e => e.BaseType == null
                     && e.GetMappingStrategy() == RelationalAnnotationNames.TptMappingStrategy))
        {
            var mappings = string.Join(", ", root.GetDerivedTypesInclusive().Select(e =>
                $"'{e.DisplayName()}' to '{e.GetTableName() ?? "(none)"}'"));
            throw new InvalidOperationException(
                $"The entity type hierarchy of '{root.DisplayName()}' uses table-per-type (TPT) mapping: {mappings}. "
                + "The Couchbase provider does not support TPT. Use table-per-hierarchy (TPH) instead: "
                + "map the derived types to the collection of the base type, and do not call UseTptMappingStrategy.");
        }
    }

    /// <summary>
    /// Rejects table splitting: entity types that are not owned, have a key and are not in one
    /// hierarchy, in one collection. Each would write a document under the same key.
    /// </summary>
    protected override void ValidateSharedTableCompatibility(
        IReadOnlyList<IEntityType> mappedTypes,
        in StoreObjectIdentifier storeObject,
        IDiagnosticsLogger<DbLoggerCategory.Model.Validation> logger)
    {
        // Before the base check, which rejects some of these mappings with a message that does not
        // say what to do instead.
        var hierarchies = mappedTypes
            .Where(e => !e.IsOwned() && e.FindPrimaryKey() != null)
            .GroupBy(e => e.GetRootType())
            .ToList();
        if (hierarchies.Count > 1)
        {
            // Name each hierarchy by its root when the root is in this collection (TPH). In TPC the
            // root can be in another collection or in none, so name the types that are in this one.
            var names = string.Join(", ", hierarchies
                .SelectMany(g => g.Contains(g.Key) ? [g.Key] : g.AsEnumerable())
                .Select(e => $"'{e.DisplayName()}'"));
            throw new InvalidOperationException(
                $"The entity types {names} are mapped to the same collection '{storeObject.Name}'. "
                + "The Couchbase provider does not support table splitting: it stores each entity as its own "
                + "document, keyed by its primary key, and one entity type or one inheritance hierarchy in "
                + "each collection. Map each entity type to its own collection. If the data of one type "
                + "belongs to another, make it an owned type (OwnsOne), which is stored inside its owner's "
                + "document.");
        }

        base.ValidateSharedTableCompatibility(mappedTypes, storeObject, logger);
    }

    /// <summary>
    /// A TPC hierarchy stores each concrete type in its own collection, so a generated key must be
    /// unique across them. EF Core warns about any generated TPC key, because an identity column
    /// generates values per table. A key drawn from a Couchbase sequence is shared by the whole
    /// hierarchy, so it is accepted; any other generated TPC key still gets the warning.
    /// </summary>
    protected override void ValidateValueGeneration(
        IEntityType entityType, IKey key, IDiagnosticsLogger<DbLoggerCategory.Model.Validation> logger)
    {
        if (key.Properties.All(p => p.ValueGenerated == ValueGenerated.Never
                || p.FindAnnotation(CouchbaseValueGeneratorSelector.SequenceNameAnnotation) != null))
        {
            return;
        }

        base.ValidateValueGeneration(entityType, key, logger);
    }

    /// <summary>
    /// A Couchbase sequence produces integers, so it can only feed an integer (or decimal) property.
    /// </summary>
    private static void ValidateSequenceTypes(IModel model)
    {
        foreach (var entityType in model.GetEntityTypes())
        {
            foreach (var property in entityType.GetDeclaredProperties())
            {
                if (property.FindAnnotation(CouchbaseValueGeneratorSelector.SequenceNameAnnotation) is null)
                {
                    continue;
                }

                var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
                if (!CouchbaseSequenceTypes.IsSupported(type))
                {
                    throw new InvalidOperationException(
                        $"Cannot use Couchbase sequence for property '{entityType.DisplayName()}.{property.Name}' "
                        + $"because the property type '{property.ClrType.Name}' is not supported. "
                        + "Supported types are: int, long, short, byte, uint, ulong, ushort, decimal.");
                }
            }
        }
    }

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
