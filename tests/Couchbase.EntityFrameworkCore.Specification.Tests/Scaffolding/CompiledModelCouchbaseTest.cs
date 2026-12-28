using System.Runtime.CompilerServices;
using Couchbase.EntityFrameworkCore.SpecificationTests.Query;
using Couchbase.EntityFrameworkCore.SpecificationTests.TestUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Scaffolding;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Xunit;

namespace Couchbase.EntityFrameworkCore.SpecificationTests.Scaffolding;

// Compiled models (dotnet ef dbcontext optimize): generate the model's C# code, compile it, and
// compare it with the model built at run time. The generated code is also compared with the files
// in Baselines/<test>; set EF_TEST_REWRITE_BASELINES=1 to write them once the provider supports
// compiled models.
public class CompiledModelCouchbaseTest(NonSharedFixture fixture)
    : CompiledModelRelationalTestBase(fixture), IClassFixture<NonSharedFixture>
{
    protected override TestHelpers TestHelpers => CouchbaseTestHelpers.Instance;

    protected override ITestStoreFactory TestStoreFactory => SqlLoggingCouchbaseTestStoreFactory.ForStore(StoreName);

    protected override BuildSource AddReferences(BuildSource build, [CallerFilePath] string filePath = "")
    {
        base.AddReferences(build, filePath);
        build.References.Add(BuildReference.ByName("Couchbase.EntityFrameworkCore"));
        build.References.Add(BuildReference.ByName("Couchbase.NetClient"));
        return build;
    }

    // Features Couchbase or the provider does not have (see NotSupported).
    // The base class also has a protected BigModel(bool, string) helper, which xUnit1024 flags.
#pragma warning disable xUnit1024
    [ConditionalFact(Skip = NotSupported.Tpt)]
    public override Task BigModel()
        => base.BigModel();
#pragma warning restore xUnit1024

    [ConditionalFact(Skip = NotSupported.Tpt)]
    public override Task No_NativeAOT()
        => base.No_NativeAOT();
}
