using Couchbase.EntityFrameworkCore.Diagnostics.Internal;
using System.Reflection;
using Couchbase.EntityFrameworkCore.ValueGeneration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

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
    }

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
