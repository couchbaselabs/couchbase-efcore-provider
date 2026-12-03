using Couchbase.EntityFrameworkCore.SpecificationTests.Query;
using Couchbase.EntityFrameworkCore.SpecificationTests.TestUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Query.Associations.ComplexTableSplitting;
using Microsoft.EntityFrameworkCore.Query.Associations.OwnedTableSplitting;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Xunit.Abstractions;

namespace Couchbase.EntityFrameworkCore.SpecificationTests.Associations;

// EF's "associations" matrix with owned and complex types mapped without ToJson. On a relational
// database these types are columns of the owner's table (table splitting). Here they are fields of
// the owner's document, which is the provider's default mapping for OwnsOne.

// ---------- Owned types without ToJson ----------
public class OwnedTableSplittingCouchbaseFixture : OwnedTableSplittingRelationalFixtureBase
{
    // Queries Include several collections; EF's test defaults turn this performance warning into an
    // error (as in GraphUpdatesCouchbaseTest).
    public override DbContextOptionsBuilder AddOptions(DbContextOptionsBuilder builder)
        => base.AddOptions(builder).ConfigureWarnings(w => w.Ignore(RelationalEventId.MultipleCollectionIncludeWarning));

    protected override ITestStoreFactory TestStoreFactory => SqlLoggingCouchbaseTestStoreFactory.ForStore(StoreName);

    // A transaction cannot be shared across Couchbase connections; the join is a no-op.
    public override void UseTransaction(DatabaseFacade facade, IDbContextTransaction transaction) { }

    protected override void OnModelCreating(ModelBuilder modelBuilder, DbContext context)
    {
        base.OnModelCreating(modelBuilder, context);
        CouchbaseSpecModel.Apply(modelBuilder, context);
    }
}

public class OwnedTableSplittingProjectionCouchbaseTest(OwnedTableSplittingCouchbaseFixture fixture, ITestOutputHelper output)
    : OwnedTableSplittingProjectionRelationalTestBase<OwnedTableSplittingCouchbaseFixture>(fixture, output);

public class OwnedTableSplittingMiscellaneousCouchbaseTest(OwnedTableSplittingCouchbaseFixture fixture, ITestOutputHelper output)
    : OwnedTableSplittingMiscellaneousRelationalTestBase<OwnedTableSplittingCouchbaseFixture>(fixture, output);

public class OwnedTableSplittingPrimitiveCollectionCouchbaseTest(OwnedTableSplittingCouchbaseFixture fixture, ITestOutputHelper output)
    : OwnedTableSplittingPrimitiveCollectionRelationalTestBase<OwnedTableSplittingCouchbaseFixture>(fixture, output);

public class OwnedTableSplittingStructuralEqualityCouchbaseTest(OwnedTableSplittingCouchbaseFixture fixture, ITestOutputHelper output)
    : OwnedTableSplittingStructuralEqualityRelationalTestBase<OwnedTableSplittingCouchbaseFixture>(fixture, output);

// ---------- Complex types without ToJson ----------
public class ComplexTableSplittingCouchbaseFixture : ComplexTableSplittingRelationalFixtureBase
{
    protected override ITestStoreFactory TestStoreFactory => SqlLoggingCouchbaseTestStoreFactory.ForStore(StoreName);

    public override void UseTransaction(DatabaseFacade facade, IDbContextTransaction transaction) { }

    protected override void OnModelCreating(ModelBuilder modelBuilder, DbContext context)
    {
        base.OnModelCreating(modelBuilder, context);
        CouchbaseSpecModel.Apply(modelBuilder, context);
    }
}

public class ComplexTableSplittingProjectionCouchbaseTest(ComplexTableSplittingCouchbaseFixture fixture, ITestOutputHelper output)
    : ComplexTableSplittingProjectionRelationalTestBase<ComplexTableSplittingCouchbaseFixture>(fixture, output);

public class ComplexTableSplittingMiscellaneousCouchbaseTest(ComplexTableSplittingCouchbaseFixture fixture, ITestOutputHelper output)
    : ComplexTableSplittingMiscellaneousRelationalTestBase<ComplexTableSplittingCouchbaseFixture>(fixture, output);

public class ComplexTableSplittingPrimitiveCollectionCouchbaseTest(ComplexTableSplittingCouchbaseFixture fixture, ITestOutputHelper output)
    : ComplexTableSplittingPrimitiveCollectionRelationalTestBase<ComplexTableSplittingCouchbaseFixture>(fixture, output);

public class ComplexTableSplittingStructuralEqualityCouchbaseTest(ComplexTableSplittingCouchbaseFixture fixture, ITestOutputHelper output)
    : ComplexTableSplittingStructuralEqualityRelationalTestBase<ComplexTableSplittingCouchbaseFixture>(fixture, output);

// Own store, as for ComplexJsonBulkUpdate: bulk writes inside a transaction are not rolled back.
public class ComplexTableSplittingBulkUpdateCouchbaseFixture : ComplexTableSplittingCouchbaseFixture
{
    protected override string StoreName => "ComplexTableSplittingBulkUpdate";
}

public class ComplexTableSplittingBulkUpdateCouchbaseTest(ComplexTableSplittingBulkUpdateCouchbaseFixture fixture, ITestOutputHelper output)
    : ComplexTableSplittingBulkUpdateRelationalTestBase<ComplexTableSplittingBulkUpdateCouchbaseFixture>(fixture, output);
