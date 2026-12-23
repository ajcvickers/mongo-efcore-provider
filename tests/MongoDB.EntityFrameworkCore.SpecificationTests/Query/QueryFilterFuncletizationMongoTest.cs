/* Copyright 2023-present MongoDB Inc.
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 * http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.TestUtilities;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;

namespace MongoDB.EntityFrameworkCore.SpecificationTests.Query;

public class QueryFilterFuncletizationMongoTest : QueryFilterFuncletizationTestBase<QueryFilterFuncletizationMongoTest.QueryFilterFuncletizationMongoFixture>
{
    public QueryFilterFuncletizationMongoTest(QueryFilterFuncletizationMongoFixture fixture)
        : base(fixture)
        => Fixture.TestMqlLoggerFactory.Clear();

    [ConditionalFact]
    public virtual void Check_all_tests_overridden()
        => TestHelpers.AssertAllMethodsOverridden(GetType());

    public override void DbContext_property_parameter_does_not_clash_with_closure_parameter_name()
    {
        base.DbContext_property_parameter_does_not_clash_with_closure_parameter_name();

        AssertMql(
            """
FieldFilter.{ "$match" : { "$and" : [{ "IsEnabled" : { "$eq" : false } }, { "IsEnabled" : { "$eq" : false } }] } }
""");
    }

    public override void DbContext_field_is_parameterized()
    {
        base.DbContext_field_is_parameterized();

        AssertMql(
            """
FieldFilter.{ "$match" : { "IsEnabled" : { "$eq" : false } } }
""",
            //
            """
FieldFilter.{ "$match" : { "IsEnabled" : { "$eq" : true } } }
""");
    }

    public override void DbContext_property_is_parameterized()
    {
        base.DbContext_property_is_parameterized();

        AssertMql(
            """
PropertyFilter.{ "$match" : { "IsEnabled" : { "$eq" : false } } }
""",
            //
            """
PropertyFilter.{ "$match" : { "IsEnabled" : { "$eq" : true } } }
""");
    }

    public override void DbContext_method_call_is_parameterized()
    {
        base.DbContext_method_call_is_parameterized();

        AssertMql(
            """
MethodCallFilter.{ "$match" : { "Tenant" : { "$eq" : 2 } } }
""");
    }

    public override void DbContext_list_is_parameterized()
    {
        base.DbContext_list_is_parameterized();

        AssertMql(
            """
ListFilter.{ "$match" : { "Tenant" : { "$in" : [] } } }
""",
            //
            """
ListFilter.{ "$match" : { "Tenant" : { "$in" : [] } } }
""",
            //
            """
ListFilter.{ "$match" : { "Tenant" : { "$in" : [1] } } }
""",
            //
            """
ListFilter.{ "$match" : { "Tenant" : { "$in" : [2, 3] } } }
""");
    }

    public override void DbContext_property_chain_is_parameterized()
    {
        base.DbContext_property_chain_is_parameterized();

        AssertMql(
            """
PropertyChainFilter.{ "$match" : { "IsEnabled" : { "$eq" : false } } }
""",
            //
            """
PropertyChainFilter.{ "$match" : { "IsEnabled" : { "$eq" : true } } }
""");
    }

    public override void DbContext_property_method_call_is_parameterized()
    {
        base.DbContext_property_method_call_is_parameterized();

        AssertMql(
            """
PropertyMethodCallFilter.{ "$match" : { "Tenant" : { "$eq" : 2 } } }
""");
    }

    public override void DbContext_method_call_chain_is_parameterized()
    {
        base.DbContext_method_call_chain_is_parameterized();

        AssertMql(
            """
MethodCallChainFilter.{ "$match" : { "Tenant" : { "$eq" : 2 } } }
""");
    }

    public override void DbContext_complex_expression_is_parameterized()
    {
        base.DbContext_complex_expression_is_parameterized();

        AssertMql(
            """
ComplexFilter.{ "$match" : { "$and" : [{ "IsEnabled" : { "$eq" : false } }, { "$expr" : true }] } }
""",
            //
            """
ComplexFilter.{ "$match" : { "$and" : [{ "IsEnabled" : { "$eq" : true } }, { "$expr" : true }] } }
""",
            //
            """
ComplexFilter.{ "$match" : { "$and" : [{ "IsEnabled" : { "$eq" : true } }, { "$expr" : false }] } }
""");
    }

    public override void DbContext_property_based_filter_does_not_short_circuit()
    {
        base.DbContext_property_based_filter_does_not_short_circuit();

        AssertMql(
            """
ShortCircuitFilter.{ "$match" : { "$and" : [{ "IsDeleted" : { "$ne" : true } }, { "$or" : [{ "$expr" : false }, { "IsModerated" : { "$eq" : true } }] }] } }
""",
            //
            """
ShortCircuitFilter.{ "$match" : { "$and" : [{ "IsDeleted" : { "$ne" : true } }, { "$or" : [{ "$expr" : false }, { "IsModerated" : { "$eq" : false } }] }] } }
""",
            //
            """
ShortCircuitFilter.{ "$match" : { "$and" : [{ "IsDeleted" : { "$ne" : true } }, { "$or" : [{ "$expr" : true }, { "IsModerated" : { "$eq" : null } }] }] } }
""");
    }

    public override void EntityTypeConfiguration_DbContext_field_is_parameterized()
    {
        base.EntityTypeConfiguration_DbContext_field_is_parameterized();

        AssertMql(
            """
EntityTypeConfigurationFieldFilter.{ "$match" : { "IsEnabled" : { "$eq" : false } } }
""",
            //
            """
EntityTypeConfigurationFieldFilter.{ "$match" : { "IsEnabled" : { "$eq" : true } } }
""");
    }

    public override void EntityTypeConfiguration_DbContext_property_is_parameterized()
    {
        base.EntityTypeConfiguration_DbContext_property_is_parameterized();

        AssertMql(
            """
EntityTypeConfigurationPropertyFilter.{ "$match" : { "IsEnabled" : { "$eq" : false } } }
""",
            //
            """
EntityTypeConfigurationPropertyFilter.{ "$match" : { "IsEnabled" : { "$eq" : true } } }
""");
    }

    public override void EntityTypeConfiguration_DbContext_method_call_is_parameterized()
    {
        base.EntityTypeConfiguration_DbContext_method_call_is_parameterized();

        AssertMql(
            """
EntityTypeConfigurationMethodCallFilter.{ "$match" : { "Tenant" : { "$eq" : 2 } } }
""");
    }

    public override void EntityTypeConfiguration_DbContext_property_chain_is_parameterized()
    {
        base.EntityTypeConfiguration_DbContext_property_chain_is_parameterized();

        AssertMql(
            """
EntityTypeConfigurationPropertyChainFilter.{ "$match" : { "IsEnabled" : { "$eq" : false } } }
""",
            //
            """
EntityTypeConfigurationPropertyChainFilter.{ "$match" : { "IsEnabled" : { "$eq" : true } } }
""");
    }

    public override void Local_method_DbContext_field_is_parameterized()
    {
        base.Local_method_DbContext_field_is_parameterized();

        AssertMql(
            """
LocalMethodFilter.{ "$match" : { "IsEnabled" : { "$eq" : false } } }
""",
            //
            """
LocalMethodFilter.{ "$match" : { "IsEnabled" : { "$eq" : true } } }
""");
    }

    public override void Local_static_method_DbContext_property_is_parameterized()
    {
        base.Local_static_method_DbContext_property_is_parameterized();

        AssertMql(
            """
LocalMethodParamsFilter.{ "$match" : { "IsEnabled" : { "$eq" : false } } }
""",
            //
            """
LocalMethodParamsFilter.{ "$match" : { "IsEnabled" : { "$eq" : true } } }
""");
    }

    public override void Remote_method_DbContext_property_method_call_is_parameterized()
    {
        base.Remote_method_DbContext_property_method_call_is_parameterized();

        AssertMql(
            """
RemoteMethodParamsFilter.{ "$match" : { "Tenant" : { "$eq" : 2 } } }
""");
    }

    public override void Extension_method_DbContext_field_is_parameterized()
    {
        base.Extension_method_DbContext_field_is_parameterized();

        AssertMql(
            """
ExtensionBuilderFilter.{ "$match" : { "IsEnabled" : { "$eq" : false } } }
""",
            //
            """
ExtensionBuilderFilter.{ "$match" : { "IsEnabled" : { "$eq" : true } } }
""");
    }

    public override void Extension_method_DbContext_property_chain_is_parameterized()
    {
        base.Extension_method_DbContext_property_chain_is_parameterized();

        AssertMql(
            """
ExtensionContextFilter.{ "$match" : { "IsEnabled" : { "$eq" : false } } }
""",
            //
            """
ExtensionContextFilter.{ "$match" : { "IsEnabled" : { "$eq" : true } } }
""");
    }

    public override void Using_DbSet_in_filter_works()
    {
        // Fails: Cross-document navigation access issue EF-216
        SpecFails.Throws(() => base.Using_DbSet_in_filter_works(), "Unsupported cross-DbSet query");
    }

    public override void Using_Context_set_method_in_filter_works()
    {
        // Fails: Cross-document navigation access issue EF-216
        SpecFails.Throws(() => base.Using_Context_set_method_in_filter_works(), "Unsupported cross-DbSet query");
    }

    public override void Static_member_from_dbContext_is_inlined()
    {
        base.Static_member_from_dbContext_is_inlined();

        AssertMql(
            """
DbContextStaticMemberFilter.{ "$match" : { "UserId" : { "$ne" : 1 } } }
""");
    }

    public override void Static_member_from_non_dbContext_is_inlined()
    {
        base.Static_member_from_non_dbContext_is_inlined();

        AssertMql(
            """
StaticMemberFilter.{ "$match" : { "IsEnabled" : { "$eq" : true } } }
""");
    }

    public override void Local_variable_from_OnModelCreating_is_inlined()
    {
        base.Local_variable_from_OnModelCreating_is_inlined();

        AssertMql(
            """
LocalVariableFilter.{ "$match" : { "IsEnabled" : { "$eq" : true } } }
""");
    }

    public override void Local_variable_from_OnModelCreating_can_throw_exception()
    {
        base.Local_variable_from_OnModelCreating_can_throw_exception();

        AssertMql();
    }

    public override void Method_parameter_is_inlined()
    {
        base.Method_parameter_is_inlined();

        AssertMql(
            """
ParameterFilter.{ "$match" : { "Tenant" : { "$eq" : 0 } } }
""");
    }

    public override void Using_multiple_context_in_filter_parametrize_only_current_context()
    {
        base.Using_multiple_context_in_filter_parametrize_only_current_context();

        AssertMql(
            """
MultiContextFilter.{ "$match" : { "IsEnabled" : { "$eq" : false }, "BossId" : { "$eq" : 1 } } }
""",
            //
            """
MultiContextFilter.{ "$match" : { "IsEnabled" : { "$eq" : true }, "BossId" : { "$eq" : 1 } } }
""");
    }

    public override void Using_multiple_entities_with_filters_reuses_parameters()
    {
        base.Using_multiple_entities_with_filters_reuses_parameters();

        AssertMql(
            """
DeDupeFilter1.{ "$match" : { "Tenant" : { "$eq" : 1 } } }, { "$lookup" : { "from" : "DeDupeFilter3", "let" : { "localField" : "$_id" }, "pipeline" : [{ "$match" : { "$expr" : { "$eq" : ["$DeDupeFilter1Id", "$$localField"] } } }, { "$match" : { "Tenant" : { "$eq" : 1 } } }], "as" : "_lookup_DeDupeFilter3s" } }, { "$lookup" : { "from" : "DeDupeFilter2", "let" : { "localField" : "$_id" }, "pipeline" : [{ "$match" : { "$expr" : { "$eq" : ["$DeDupeFilter1Id", "$$localField"] } } }, { "$match" : { "TenantX" : { "$eq" : 1 } } }], "as" : "_lookup_DeDupeFilter2s" } }
""");
    }

    private void AssertMql(params string[] expected)
        => Fixture.TestMqlLoggerFactory.AssertBaseline(expected);

    public class QueryFilterFuncletizationMongoFixture : QueryFilterFuncletizationFixtureBase
    {
        private ITestStoreFactory? _testStoreFactory;

        protected override ITestStoreFactory TestStoreFactory
            => _testStoreFactory!;

        protected override string StoreName { get; } = TestDatabaseNamer.GetUniqueDatabaseName("QFFunc");

        public TestMqlLoggerFactory TestMqlLoggerFactory
            => (TestMqlLoggerFactory)ListLoggerFactory;

        protected override void OnModelCreating(ModelBuilder modelBuilder, DbContext context)
        {
            base.OnModelCreating(modelBuilder, context);
            MongoSpecModelHelpers.MapSingleKeysToId(modelBuilder, generateIntegerKeys: true);
        }

        public override async LifetimeTask InitializeAsync()
        {
            var server = await TestServer.GetOrInitializeTestServerAsync(MongoCondition.None);
            _testStoreFactory = new MongoTestStoreFactory(server, pinDefaultQueryProvider: true);

            await base.InitializeAsync();
        }
    }
}
