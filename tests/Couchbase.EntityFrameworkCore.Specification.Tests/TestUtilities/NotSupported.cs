namespace Couchbase.EntityFrameworkCore.SpecificationTests.TestUtilities;

/// <summary>
/// Skip reasons for spec tests that test a feature Couchbase or the provider does not have by
/// design. Until the user documentation describes these limitations, these constants are the
/// record of them: the docs should be written from this list. Use one of them as the
/// <c>Skip</c> of an override, so that a search for <c>NotSupported.</c> finds every test each
/// limitation skips. A test that fails because of a provider bug is not skipped here: it stays in
/// known-failures.txt with a cause in scripts/root-causes.tsv. (CBEF-156)
/// </summary>
public static class NotSupported
{
    private const string Prefix = "Not supported: ";

    public const string StoreConstraints = Prefix
        + "Couchbase has no foreign keys or unique constraints, so the store does not cascade deletes, set "
        + "foreign keys to null, or reject duplicate values. EF Core still does these for tracked entities.";

    public const string QueryCommands = Prefix
        + "queries do not go through EF Core's relational command pipeline (DbCommand and DbDataReader), so "
        + "command interceptors and command events do not see them.";

    public const string SaveCommands = Prefix
        + "SaveChanges writes documents with key-value operations, not SQL commands, so there are no "
        + "commands for a test to count or inspect.";

    public const string SpatialTypes = Prefix
        + "the provider has no mapping for NetTopologySuite spatial types (Point, LineString, Polygon and "
        + "others).";

    public const string AmbientTransactions = Prefix
        + "System.Transactions ambient transactions (TransactionScope) are not supported.";

    public const string Tpt = Prefix
        + "table-per-type (TPT) inheritance mapping is not supported; the provider rejects it when the model "
        + "is built. Use TPH or TPC.";

    public const string CorrelatedSubqueryPredicate = Prefix
        + "the query service rejects this correlated subquery in a predicate (\"Sargable index not sarged\").";
}
