using System.Reflection;
using Couchbase.EntityFrameworkCore.Diagnostics.Internal;
using Couchbase.EntityFrameworkCore.Infrastructure.Internal;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Couchbase.EntityFrameworkCore.SpecificationTests.Infrastructure;

// The ContextInitialized log message: provider name, version and options. No server is needed,
// because the tests only build the model.
public class LoggingCouchbaseTest : LoggingTestBase
{
    protected override DbContextOptionsBuilder CreateOptionsBuilder(IServiceCollection services)
    {
        // The provider's AddEntityFrameworkCouchbase needs the options extension, so it cannot build
        // an internal service provider here. Pass the test's logger factory, if it has one, instead.
        var builder = new DbContextOptionsBuilder();
        var loggerFactory = services.BuildServiceProvider().GetService<ILoggerFactory>();
        if (loggerFactory != null)
        {
            builder.UseLoggerFactory(loggerFactory);
        }

        return builder.UseCouchbase("couchbase://localhost", o =>
        {
            o.Bucket = "LoggingTest";
            o.Scope = "LoggingTest";
        });
    }

    protected override TestLogger CreateTestLogger()
        => new TestLogger<CouchbaseLoggingDefinitions>();

    protected override string ProviderName
        => "Couchbase.EntityFrameworkCore";

    protected override string ProviderVersion
        => typeof(CouchbaseOptionsExtension).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
}
