using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.BulkUpdates;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Scaffolding;
using Microsoft.EntityFrameworkCore.Update;

namespace Couchbase.EntityFrameworkCore.SpecificationTests;

/// <summary>
/// Fails when an EF Core specification test class exists that this project neither extends nor
/// explicitly opts out of via <see cref="IgnoredTestBases"/>. It is the checklist for coverage and
/// flags new upstream test classes after an EF Core upgrade: wire them, or list them here with the
/// reason they do not apply.
/// </summary>
public class CouchbaseComplianceTest : RelationalComplianceTestBase
{
    protected override Assembly TargetAssembly => typeof(CouchbaseComplianceTest).Assembly;

    protected override ICollection<Type> IgnoredTestBases { get; } = new HashSet<Type>
    {
        // TPT inheritance: not supported; the provider rejects it when the model is built.
        typeof(TPTGearsOfWarQueryRelationalTestBase<>),
        typeof(TPTManyToManyQueryRelationalTestBase<>),
        typeof(TPTManyToManyNoTrackingQueryRelationalTestBase<>),
        typeof(TPTRelationshipsQueryTestBase<>),
        typeof(TPTInheritanceQueryTestBase<>),
        typeof(TPTFiltersInheritanceQueryTestBase<>),
        typeof(TPTInheritanceBulkUpdatesTestBase<>),
        typeof(TPTFiltersInheritanceBulkUpdatesTestBase<>),
        typeof(TPTTableSplittingTestBase),

        // Entity table splitting and entity splitting: the provider rejects both when the model is
        // built. (Owned and complex types in the owner's document are wired: see
        // Associations/TableSplittingCouchbaseTests.cs.)
        typeof(TableSplittingTestBase),
        typeof(EntitySplittingTestBase),
        typeof(EntitySplittingQueryTestBase),
        typeof(ComplexNavigationsSharedTypeQueryTestBase<>),
        typeof(ComplexNavigationsSharedTypeQueryRelationalTestBase<>),
        typeof(ComplexNavigationsCollectionsSharedTypeQueryTestBase<>),
        typeof(ComplexNavigationsCollectionsSharedTypeQueryRelationalTestBase<>),
        typeof(ComplexNavigationsCollectionsSplitSharedTypeQueryRelationalTestBase<>),

        // Migrations: Couchbase has no schema to migrate; EnsureCreated creates collections and indexes.
        typeof(MigrationsTestBase<>),
        typeof(MigrationsSqlGeneratorTestBase),
        typeof(MigrationsInfrastructureTestBase<>),

        // Design-time services for reverse engineering and migrations scaffolding: Couchbase has no
        // schema to scaffold from and no migrations.
        typeof(DesignTimeTestBase<>),

        // Stored procedures: Couchbase has none.
        typeof(StoredProcedureUpdateTestBase),
        typeof(FromSqlSprocQueryTestBase<>),

        // Spatial types: SQL++ has no equivalent of the NetTopologySuite types and functions.
        typeof(SpatialTestBase<>),
        typeof(SpatialQueryTestBase<>),
        typeof(SpatialQueryRelationalTestBase<>),

        // Relational UPDATE/INSERT SQL text: the provider saves through KV and sub-document operations.
        typeof(UpdateSqlGeneratorTestBase),

        // Precompiled queries (NativeAOT): not implemented yet.
        typeof(PrecompiledQueryRelationalTestBase),
        typeof(PrecompiledSqlPregenerationQueryRelationalTestBase),
        typeof(AdHocPrecompiledQueryRelationalTestBase),

        // Needs a RelationalDbContextOptionsBuilder; the provider's options builder is not one (open decision).
        typeof(LoggingRelationalTestBase<,>),
    };
}
