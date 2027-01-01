using System.Text.Json;
using Couchbase.EntityFrameworkCore.Diagnostics;
using Couchbase.EntityFrameworkCore.Infrastructure;
using Couchbase.EntityFrameworkCore.Infrastructure.Internal;
using Couchbase.EntityFrameworkCore.Storage.Internal;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Couchbase.EntityFrameworkCore.Extensions;

public static class CouchbaseDbContextOptionsBuilderExtensions
{
    public static DbContextOptionsBuilder UseCouchbaseProvider(
        this CouchbaseDbContextOptionsBuilder couchbaseDbContextOptions,
        ClusterOptions clusterOptions,
        Action<CouchbaseDbContextOptionsBuilder>? couchbaseOptionsAction = null)
    {
        ArgumentNullException.ThrowIfNull(couchbaseDbContextOptions);

        var couchbaseDbContextOptionsBuilder = new CouchbaseDbContextOptionsBuilder(couchbaseDbContextOptions.OptionsBuilder, clusterOptions);
        couchbaseOptionsAction?.Invoke(couchbaseDbContextOptionsBuilder);

        var extension = GetOrCreateExtension(couchbaseDbContextOptions.OptionsBuilder, clusterOptions, couchbaseDbContextOptionsBuilder);

        ((IDbContextOptionsBuilderInfrastructure)couchbaseDbContextOptions).AddOrUpdateExtension(extension);
        ConfigureWarnings(couchbaseDbContextOptions.OptionsBuilder);
        
        // Add the save changes interceptor for deferred change tracking in transactions
        AddSaveChangesInterceptor(couchbaseDbContextOptions.OptionsBuilder);

        return couchbaseDbContextOptions.OptionsBuilder;
    }

    public static DbContextOptionsBuilder UseCouchbaseProvider(
        this DbContextOptionsBuilder optionsBuilder,
        ClusterOptions clusterOptions,
        Action<CouchbaseDbContextOptionsBuilder>? couchbaseOptionsAction = null)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);

        var couchbaseDbContextOptionsBuilder = new CouchbaseDbContextOptionsBuilder(optionsBuilder, clusterOptions);
        couchbaseOptionsAction?.Invoke(couchbaseDbContextOptionsBuilder);

        var extension = GetOrCreateExtension(optionsBuilder, clusterOptions, couchbaseDbContextOptionsBuilder);
        ((IDbContextOptionsBuilderInfrastructure)optionsBuilder).AddOrUpdateExtension(extension);
        ConfigureWarnings(optionsBuilder);
        
        // Add the save changes interceptor for deferred change tracking in transactions
        AddSaveChangesInterceptor(optionsBuilder);

        return optionsBuilder;
    }
    
    /// <summary>
    /// Sets the naming policy applied to every document field name (see
    /// <see cref="ICouchbaseDbContextOptionsBuilder.FieldNamingPolicy"/>), for example
    /// <see cref="JsonNamingPolicy.CamelCase"/>. Pass <c>null</c> (the default) to use the EF Core
    /// property and navigation names.
    /// </summary>
    public static CouchbaseDbContextOptionsBuilder UseFieldNamingPolicy(
        this CouchbaseDbContextOptionsBuilder builder,
        JsonNamingPolicy? policy)
    {
        builder.FieldNamingPolicy = policy;
        return builder;
    }

    /// <summary>
    /// Sets the .NET custom <see cref="DateTime"/> format string this provider assumes when
    /// comparing against or generating <see cref="DateTime"/> string values in SQL++. Defaults to
    /// <c>"yyyy-MM-ddTHH:mm:ss.FFFK"</c>. See <see cref="CouchbaseDbContextOptionsBuilder.DateTimeFormat"/>
    /// for the supported token set.
    /// </summary>
    public static CouchbaseDbContextOptionsBuilder UseDateTimeFormat(
        this CouchbaseDbContextOptionsBuilder builder,
        string format)
    {
        builder.DateTimeFormat = format;
        return builder;
    }

    /// <summary>
    /// Sets how an entity's primary key is turned into its Couchbase document key, and optionally the
    /// delimiter between the parts of a composite key. Defaults to
    /// <see cref="CouchbaseDocumentKeyFormat.V2"/>. Use <see cref="CouchbaseDocumentKeyFormat.Legacy"/>
    /// for documents saved by 1.x; see <see cref="CouchbaseDocumentKeyFormat"/> for the differences.
    /// Switching an existing collection changes its documents' keys and is not migrated automatically.
    /// </summary>
    public static CouchbaseDbContextOptionsBuilder UseDocumentKeyFormat(
        this CouchbaseDbContextOptionsBuilder builder,
        CouchbaseDocumentKeyFormat format,
        char delimiter = '_')
    {
        builder.DocumentKeyFormat = format;
        builder.DocumentKeyDelimiter = delimiter;
        return builder;
    }

    internal static void AddSaveChangesInterceptor(DbContextOptionsBuilder optionsBuilder)
    {
        var coreOptionsExtension = optionsBuilder.Options.FindExtension<CoreOptionsExtension>()
                                   ?? new CoreOptionsExtension();

        // Check if interceptor is already added
        var existingInterceptors = coreOptionsExtension.Interceptors ?? Enumerable.Empty<IInterceptor>();
        if (existingInterceptors.OfType<CouchbaseSaveChangesInterceptor>().Any())
        {
            return;
        }

        // Add the interceptor
        var interceptor = new CouchbaseSaveChangesInterceptor();
        coreOptionsExtension = coreOptionsExtension.WithInterceptors(
            existingInterceptors.Append(interceptor).ToArray());

        ((IDbContextOptionsBuilderInfrastructure)optionsBuilder).AddOrUpdateExtension(coreOptionsExtension);
    }

    internal static CouchbaseOptionsExtension GetOrCreateExtension(DbContextOptionsBuilder optionsBuilder,
        ClusterOptions clusterOptions, CouchbaseDbContextOptionsBuilder couchbaseDbContextOptionsBuilder)
        => optionsBuilder.Options.FindExtension<CouchbaseOptionsExtension>()
            is CouchbaseOptionsExtension existing
            ? new CouchbaseOptionsExtension(existing)
            : new CouchbaseOptionsExtension(couchbaseDbContextOptionsBuilder);

    internal static void ConfigureWarnings(DbContextOptionsBuilder optionsBuilder)
    {
        var coreOptionsExtension = optionsBuilder.Options.FindExtension<CoreOptionsExtension>()
                                    ?? new CoreOptionsExtension();

        coreOptionsExtension = coreOptionsExtension.WithWarningsConfiguration(
            coreOptionsExtension.WarningsConfiguration
                .TryWithExplicit(RelationalEventId.AmbientTransactionWarning, WarningBehavior.Throw)
                // Synchronous I/O throws unless the application opts in (Ignore or Log).
                .TryWithExplicit(CouchbaseEventId.SyncNotSupported, WarningBehavior.Throw)
                // Nested fields under the wrong names would read as defaults and match no filter.
                .TryWithExplicit(CouchbaseEventId.NestedFieldNamesNotRenamedWarning, WarningBehavior.Throw));

        ((IDbContextOptionsBuilderInfrastructure)optionsBuilder).AddOrUpdateExtension(coreOptionsExtension);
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
