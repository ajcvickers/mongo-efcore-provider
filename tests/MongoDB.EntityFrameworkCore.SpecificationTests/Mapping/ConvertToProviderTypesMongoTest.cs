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
using Microsoft.EntityFrameworkCore.TestUtilities;
using MongoDB.EntityFrameworkCore.Diagnostics;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.SpecificationTests.Utilities;

namespace MongoDB.EntityFrameworkCore.SpecificationTests.Mapping;

public class ConvertToProviderTypesMongoTest(ConvertToProviderTypesMongoTest.ConvertToProviderTypesMongoFixture fixture)
    : ConvertToProviderTypesTestBase<ConvertToProviderTypesMongoTest.ConvertToProviderTypesMongoFixture>(fixture)
{
    [ConditionalFact]
    public virtual void Check_all_tests_overridden()
        => TestHelpers.AssertAllMethodsOverridden(GetType());

    // <generated>
    public override Task Can_compare_enum_to_constant()
        => base.Can_compare_enum_to_constant();

    public override Task Can_compare_enum_to_parameter()
        => base.Can_compare_enum_to_parameter();

    public override Task Can_filter_projection_with_captured_enum_variable(bool async)
        => base.Can_filter_projection_with_captured_enum_variable(async);

    public override Task Can_filter_projection_with_inline_enum_variable(bool async)
        => base.Can_filter_projection_with_inline_enum_variable(async);

#if !EF11
    public override Task Can_insert_and_read_back_all_non_nullable_data_types()
        => base.Can_insert_and_read_back_all_non_nullable_data_types();
#endif

#if !EF11
    public override Task Can_insert_and_read_back_all_nullable_data_types_with_values_set_to_non_null()
        => base.Can_insert_and_read_back_all_nullable_data_types_with_values_set_to_non_null();
#endif

#if !EF11
    public override Task Can_insert_and_read_back_all_nullable_data_types_with_values_set_to_null()
        => base.Can_insert_and_read_back_all_nullable_data_types_with_values_set_to_null();
#endif

#if !EF11
    public override Task Can_insert_and_read_back_non_nullable_backed_data_types()
        => base.Can_insert_and_read_back_non_nullable_backed_data_types();
#endif

#if !EF11
    public override Task Can_insert_and_read_back_nullable_backed_data_types()
        => base.Can_insert_and_read_back_nullable_backed_data_types();
#endif

    public override Task Can_insert_and_read_back_object_backed_data_types()
        => base.Can_insert_and_read_back_object_backed_data_types();

    public override Task Can_insert_and_read_back_with_binary_key()
        => base.Can_insert_and_read_back_with_binary_key();

    public override Task Can_insert_and_read_back_with_null_binary_foreign_key()
        => base.Can_insert_and_read_back_with_null_binary_foreign_key();

    public override Task Can_insert_and_read_back_with_null_string_foreign_key()
        => base.Can_insert_and_read_back_with_null_string_foreign_key();

    public override Task Can_insert_and_read_back_with_string_key()
        => base.Can_insert_and_read_back_with_string_key();

    public override Task Can_insert_and_read_with_max_length_set()
        => base.Can_insert_and_read_with_max_length_set();

    public override Task Can_insert_query_multiline_string()
        => base.Can_insert_query_multiline_string();

    public override Task Can_perform_query_with_ansi_strings_test()
        => base.Can_perform_query_with_ansi_strings_test();

    public override Task Can_perform_query_with_max_length()
        => base.Can_perform_query_with_max_length();

#if !EF11
    public override Task Can_query_using_any_data_type()
        => base.Can_query_using_any_data_type();
#endif

#if !EF11
    // Fails: Query over converted property fails binding ValueConverterSerializer EF-X303
    public override Task Can_query_using_any_data_type_nullable_shadow()
        => SpecFails.Async<global::System.ArgumentException>(() => base.Can_query_using_any_data_type_nullable_shadow(), "Expression of type 'MongoDB.EntityFrameworkCore.Serializers.ValueConve");
#endif

#if !EF11
    public override Task Can_query_using_any_data_type_shadow()
        => base.Can_query_using_any_data_type_shadow();
#endif

#if !EF11
    // Fails: Query over converted property fails binding ValueConverterSerializer EF-X303
    public override Task Can_query_using_any_nullable_data_type()
        => SpecFails.Async<global::System.ArgumentException>(() => base.Can_query_using_any_nullable_data_type(), "Expression of type 'MongoDB.EntityFrameworkCore.Serializers.ValueConve");
#endif

#if !EF11
    // Fails: System.InvalidCastException : Unable to cast object of type 'X' to type 'X'. EF-X908
    public override Task Can_query_using_any_nullable_data_type_as_literal()
        => SpecFails.ThrowsAsync(() => base.Can_query_using_any_nullable_data_type_as_literal());
#endif

#if !EF11
    public override Task Can_query_with_null_parameters_using_any_nullable_data_type()
        => base.Can_query_with_null_parameters_using_any_nullable_data_type();
#endif

    public override Task Can_read_back_bool_mapped_as_int_through_navigation()
        => base.Can_read_back_bool_mapped_as_int_through_navigation();

    // Fails: FirstOrDefault().Member under an operator is refused, naming why (OrDefaultMemberUnderOperator) EF-216
    public override Task Can_read_back_mapped_enum_from_collection_first_or_default()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_back_mapped_enum_from_collection_first_or_default(), "An OrDefault terminal (FirstOrDefault, SingleOrDefault, LastOrDefault, ElementAtOrDefault) inside an operator");

    public override void Equals_method_over_enum_works()
        => base.Equals_method_over_enum_works();

    public override void Object_equals_method_over_enum_works()
        => base.Object_equals_method_over_enum_works();

    public override Task Object_to_string_conversion()
        => base.Object_to_string_conversion();

    public override Task Optional_datetime_reading_null_from_database()
        => base.Optional_datetime_reading_null_from_database();
    // </generated>

    public class ConvertToProviderTypesMongoFixture : ConvertToProviderTypesFixtureBase
    {
        private ITestStoreFactory? _testStoreFactory;

        protected override string StoreName { get; } = TestDatabaseNamer.GetUniqueDatabaseName("ConvertToProviderTypes");

        public TestServer TestServer { get; private set; }

        public override async LifetimeTask InitializeAsync()
        {
            TestServer = await TestServer.GetOrInitializeTestServerAsync(MongoCondition.None);
            _testStoreFactory = new MongoTestStoreFactory(TestServer, pinDefaultQueryProvider: true);

            await base.InitializeAsync();
        }

        public override DbContextOptionsBuilder AddOptions(DbContextOptionsBuilder builder)
            => base.AddOptions(builder.ConfigureWarnings(w => w.Ignore(MongoEventId.ColumnAttributeWithTypeUsed)));

        protected override ITestStoreFactory TestStoreFactory
            => _testStoreFactory!;

        public override bool StrictEquality
            => true;

        public override int IntegerPrecision
            => 53;

        public override bool SupportsAnsi
            => false;

        public override bool SupportsUnicodeToAnsiConversion
            => false;

        public override bool SupportsLargeStringComparisons
            => true;

        public override bool SupportsBinaryKeys
            => false;

        public override bool SupportsDecimalComparisons
            => true;

        public override DateTime DefaultDateTime
            => new();

        public override bool PreservesDateTimeKind
            => false;
    }
}
