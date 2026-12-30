using Couchbase.EntityFrameworkCore.SpecificationTests.TestUtilities;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Xunit;

namespace Couchbase.EntityFrameworkCore.SpecificationTests.Query;

public class NorthwindMiscellaneousQueryCouchbaseTest(NorthwindQueryCouchbaseFixture<NoopModelCustomizer> fixture)
    : NorthwindMiscellaneousQueryRelationalTestBase<NorthwindQueryCouchbaseFixture<NoopModelCustomizer>>(fixture)
{
    // Features Couchbase or the provider does not have (see NotSupported).
    [ConditionalTheory(Skip = NotSupported.CorrelatedSubqueryPredicate), MemberData(nameof(IsAsyncData))]
    public override Task Where_query_composition_entity_equality_multiple_elements_SingleOrDefault(bool async)
        => base.Where_query_composition_entity_equality_multiple_elements_SingleOrDefault(async);
}
