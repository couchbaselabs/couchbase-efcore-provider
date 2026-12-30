using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Metadata.Conventions.Infrastructure;

namespace Couchbase.EntityFrameworkCore.Metadata.Conventions;

public class CouchbaseConventionSetBuilder : RelationalConventionSetBuilder
{
    public CouchbaseConventionSetBuilder(ProviderConventionSetBuilderDependencies dependencies, RelationalConventionSetBuilderDependencies relationalDependencies) 
        : base(dependencies, relationalDependencies)
    {
    }

    public override ConventionSet CreateConventionSet()
    {
        var conventionSet = base.CreateConventionSet();
        conventionSet.Replace<ValueGenerationConvention>(
            new CouchbaseValueGenerationConvention(Dependencies, RelationalDependencies));
        conventionSet.Add(new CouchbaseKeyspaceConvention(Dependencies));
        conventionSet.Add(new CouchbaseSequenceConvention(Dependencies));
        conventionSet.Add(new CouchbaseKeySequenceConvention());
        conventionSet.Add(new JsonPropertyNameConvention(Dependencies));
        conventionSet.Add(new JsonPropertyConvention(Dependencies));
        conventionSet.Add(new DateTimeFormatConvention(Dependencies));
        conventionSet.Add(new UnixMillisDateTimeConvention(Dependencies));
        conventionSet.Add(new CouchbaseMetaConvention(Dependencies));
        conventionSet.Add(new CouchbaseJsonMappingConvention());
        return conventionSet;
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
