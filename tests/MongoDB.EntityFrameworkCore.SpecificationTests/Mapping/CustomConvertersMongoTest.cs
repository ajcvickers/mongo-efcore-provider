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

public class CustomConvertersMongoTest(CustomConvertersMongoTest.CustomConvertersMongoFixture fixture)
    : CustomConvertersTestBase<CustomConvertersMongoTest.CustomConvertersMongoFixture>(fixture)
{
    [ConditionalFact]
    public virtual void Check_all_tests_overridden()
        => TestHelpers.AssertAllMethodsOverridden(GetType());

    // <generated>
#if EF11
    public override Task Can_compare_enum_to_constant()
        => base.Can_compare_enum_to_constant();
#else
    public override Task Can_compare_enum_to_constant()
        => base.Can_compare_enum_to_constant();
#endif

#if EF11
    public override Task Can_compare_enum_to_parameter()
        => base.Can_compare_enum_to_parameter();
#else
    public override Task Can_compare_enum_to_parameter()
        => base.Can_compare_enum_to_parameter();
#endif

#if EF11
    public override Task Can_filter_projection_with_captured_enum_variable(bool async)
        => base.Can_filter_projection_with_captured_enum_variable(async);
#else
    public override Task Can_filter_projection_with_captured_enum_variable(bool async)
        => base.Can_filter_projection_with_captured_enum_variable(async);
#endif

#if EF11
    public override Task Can_filter_projection_with_inline_enum_variable(bool async)
        => base.Can_filter_projection_with_inline_enum_variable(async);
#else
    public override Task Can_filter_projection_with_inline_enum_variable(bool async)
        => base.Can_filter_projection_with_inline_enum_variable(async);
#endif

    public override Task Can_insert_and_query_struct_to_string_converter_for_pk()
        => base.Can_insert_and_query_struct_to_string_converter_for_pk();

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

    // Fails: Value-converter behavior differs from the provider-agnostic expectation (not triaged) EF-X315
    public override Task Can_insert_and_read_back_with_case_insensitive_string_key()
        => SpecFails.Async<global::Xunit.Sdk.XunitException>(() => base.Can_insert_and_read_back_with_case_insensitive_string_key(), "Assert.Same() Failure: Values are not the same instance");

    public override Task Can_insert_and_read_back_with_null_binary_foreign_key()
        => base.Can_insert_and_read_back_with_null_binary_foreign_key();

    public override Task Can_insert_and_read_back_with_null_string_foreign_key()
        => base.Can_insert_and_read_back_with_null_string_foreign_key();

    public override Task Can_insert_and_read_back_with_string_key()
        => base.Can_insert_and_read_back_with_string_key();

    public override Task Can_insert_and_read_back_with_string_list()
        => base.Can_insert_and_read_back_with_string_list();

    public override Task Can_insert_and_read_with_max_length_set()
        => base.Can_insert_and_read_with_max_length_set();

#if EF11
    public override Task Can_insert_query_multiline_string()
        => base.Can_insert_query_multiline_string();
#else
    public override Task Can_insert_query_multiline_string()
        => base.Can_insert_query_multiline_string();
#endif

    public override Task Can_perform_query_with_ansi_strings_test()
        => base.Can_perform_query_with_ansi_strings_test();

    public override Task Can_perform_query_with_max_length()
        => base.Can_perform_query_with_max_length();

    public override Task Can_query_and_update_with_conversion_for_custom_struct()
        => base.Can_query_and_update_with_conversion_for_custom_struct();

    public override Task Can_query_and_update_with_conversion_for_custom_type()
        => base.Can_query_and_update_with_conversion_for_custom_type();

    public override Task Can_query_and_update_with_nullable_converter_on_primary_key()
        => base.Can_query_and_update_with_nullable_converter_on_primary_key();

    // Fails: Two documents with a null in a unique index collide (the converter maps the nullable value to null) EF-X207
    public override Task Can_query_and_update_with_nullable_converter_on_unique_index()
        => SpecFails.Async<global::MongoDB.Whippet.MongoBulkWriteException<global::MongoDB.Bson.BsonDocument>>(() => base.Can_query_and_update_with_nullable_converter_on_unique_index(), "duplicate key");

    public override Task Can_query_custom_type_not_mapped_by_default_equality(bool async)
        => base.Can_query_custom_type_not_mapped_by_default_equality(async);

#if !EF11
    public override Task Can_query_using_any_data_type()
        => base.Can_query_using_any_data_type();
#endif

#if !EF11
    public override Task Can_query_using_any_data_type_nullable_shadow()
        => base.Can_query_using_any_data_type_nullable_shadow();
#endif

#if !EF11
    public override Task Can_query_using_any_data_type_shadow()
        => base.Can_query_using_any_data_type_shadow();
#endif

#if !EF11
    public override Task Can_query_using_any_nullable_data_type()
        => base.Can_query_using_any_nullable_data_type();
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

#if EF11
    public override Task Can_read_back_bool_mapped_as_int_through_navigation()
        => base.Can_read_back_bool_mapped_as_int_through_navigation();
#else
    public override Task Can_read_back_bool_mapped_as_int_through_navigation()
        => base.Can_read_back_bool_mapped_as_int_through_navigation();
#endif

#if EF11
    public override Task Can_read_back_mapped_enum_from_collection_first_or_default()
        => base.Can_read_back_mapped_enum_from_collection_first_or_default();
#else
    public override Task Can_read_back_mapped_enum_from_collection_first_or_default()
        => base.Can_read_back_mapped_enum_from_collection_first_or_default();
#endif

    // Fails: Value-converter behavior differs from the provider-agnostic expectation (not triaged) EF-X315
    public override void Collection_enum_as_string_Contains()
        => SpecFails.Sync<global::Xunit.Sdk.XunitException>(() => base.Collection_enum_as_string_Contains(), "Assert.Contains() Failure: Sub-string not found");

    // Fails: Value-converter behavior differs from the provider-agnostic expectation (not triaged) EF-X315
    public override void Collection_property_as_scalar_Any()
        => SpecFails.Sync<global::Xunit.Sdk.XunitException>(() => base.Collection_property_as_scalar_Any(), "Assert.Throws() Failure: No exception was thrown");

    // Fails: Driver LINQ translation rejects expression over converted property, indexer or subquery EF-X314
    public override void Collection_property_as_scalar_Count_member()
        => SpecFails.Sync<global::Xunit.Sdk.XunitException>(() => base.Collection_property_as_scalar_Count_member(), "Assert.Throws() Failure: Exception type was not an exact match");

    // Fails: Value-converter behavior differs from the provider-agnostic expectation (not triaged) EF-X315
    public override void Composition_over_collection_of_complex_mapped_as_scalar()
        => SpecFails.Sync<global::Xunit.Sdk.XunitException>(() => base.Composition_over_collection_of_complex_mapped_as_scalar(), "Assert.Equal() Failure: Strings differ");

    // Fails: Query translates natively but returns different data than the expected result EF-X600
    public override Task Field_on_derived_type_retrieved_via_cast_applies_value_converter()
        => SpecFails.ThrowsAsync<global::Xunit.Sdk.EqualException>(() => base.Field_on_derived_type_retrieved_via_cast_applies_value_converter());

    // Fails: GroupBy issue EF-149
    public override void GroupBy_converted_enum()
        => SpecFails.TranslationFailed(() => base.GroupBy_converted_enum());

#if EF11
    public override Task Id_object_as_entity_key()
        => base.Id_object_as_entity_key();
#else
    public override Task Id_object_as_entity_key()
        => base.Id_object_as_entity_key();
#endif

    // Fails: Driver LINQ translation rejects expression over converted property, indexer or subquery EF-X314
    public override void Infer_type_mapping_from_in_subquery_to_item()
        => SpecFails.Sync<global::MongoDB.Whippet.Linq.ExpressionNotSupportedException>(() => base.Infer_type_mapping_from_in_subquery_to_item(), "Expression not supported: ");

    public override Task Object_to_string_conversion()
        => base.Object_to_string_conversion();

    public override Task Optional_datetime_reading_null_from_database()
        => base.Optional_datetime_reading_null_from_database();

    // Fails: Value-converter behavior differs from the provider-agnostic expectation (not triaged) EF-X315
#if EF11
    public override Task Optional_owned_with_converter_reading_non_nullable_column()
        => SpecFails.Async<global::Xunit.Sdk.XunitException>(() => base.Optional_owned_with_converter_reading_non_nullable_column(), "Assert.Throws() Failure: No exception was thrown");
#else
    public override void Optional_owned_with_converter_reading_non_nullable_column()
        => SpecFails.Sync<global::Xunit.Sdk.XunitException>(() => base.Optional_owned_with_converter_reading_non_nullable_column(), "Assert.Throws() Failure: No exception was thrown");
#endif

#if EF11
    public override Task Select_bool_with_value_conversion_is_used()
        => base.Select_bool_with_value_conversion_is_used();
#else
    public override Task Select_bool_with_value_conversion_is_used()
        => base.Select_bool_with_value_conversion_is_used();
#endif

#if EF11
    public override Task Select_conditional_bool_with_value_conversion_is_used()
        => base.Select_conditional_bool_with_value_conversion_is_used();
#else
    public override Task Select_conditional_bool_with_value_conversion_is_used()
        => base.Select_conditional_bool_with_value_conversion_is_used();
#endif

    // Fails: Driver LINQ translation rejects expression over converted property, indexer or subquery EF-X314
    public override Task Value_conversion_is_appropriately_used_for_join_condition()
        => SpecFails.Async<global::MongoDB.Whippet.Linq.ExpressionNotSupportedException>(() => base.Value_conversion_is_appropriately_used_for_join_condition(), "Expression not supported: b => new ");

    // Fails: Driver LINQ translation rejects expression over converted property, indexer or subquery EF-X314
    public override Task Value_conversion_is_appropriately_used_for_left_join_condition()
        => SpecFails.Async<global::MongoDB.Whippet.Linq.ExpressionNotSupportedException>(() => base.Value_conversion_is_appropriately_used_for_left_join_condition(), "Expression not supported: b => new ");

    // Fails: Query over converted property fails binding ValueConverterSerializer EF-X303
    public override void Value_conversion_on_enum_collection_contains()
        => SpecFails.Sync<global::System.InvalidOperationException>(() => base.Value_conversion_on_enum_collection_contains(), "MongoDB.EntityFrameworkCore.Serializers.ValueConverterSerializer`2[[Sy");

    // Fails: Driver LINQ translation rejects expression over converted property, indexer or subquery EF-X314
    public override void Value_conversion_with_property_named_value()
        => SpecFails.Sync<global::Xunit.Sdk.XunitException>(() => base.Value_conversion_with_property_named_value(), "Assert.Throws() Failure: Exception type was not an exact match");

#if EF11
    public override Task Where_bool_gets_converted_to_equality_when_value_conversion_is_used()
        => base.Where_bool_gets_converted_to_equality_when_value_conversion_is_used();
#else
    public override Task Where_bool_gets_converted_to_equality_when_value_conversion_is_used()
        => base.Where_bool_gets_converted_to_equality_when_value_conversion_is_used();
#endif

#if EF11
    public override Task Where_bool_gets_converted_to_equality_when_value_conversion_is_used_using_EFProperty()
        => base.Where_bool_gets_converted_to_equality_when_value_conversion_is_used_using_EFProperty();
#else
    public override Task Where_bool_gets_converted_to_equality_when_value_conversion_is_used_using_EFProperty()
        => base.Where_bool_gets_converted_to_equality_when_value_conversion_is_used_using_EFProperty();
#endif

    // Fails: Driver LINQ translation rejects expression over converted property, indexer or subquery EF-X314
    public override Task Where_bool_gets_converted_to_equality_when_value_conversion_is_used_using_indexer()
        => SpecFails.Async<global::MongoDB.Whippet.Linq.ExpressionNotSupportedException>(() => base.Where_bool_gets_converted_to_equality_when_value_conversion_is_used_using_indexer(), "Expression not supported: b.get_Item(\"IndexerVisible\").");

#if EF11
    public override Task Where_bool_with_value_conversion_inside_comparison_doesnt_get_converted_twice()
        => base.Where_bool_with_value_conversion_inside_comparison_doesnt_get_converted_twice();
#else
    public override Task Where_bool_with_value_conversion_inside_comparison_doesnt_get_converted_twice()
        => base.Where_bool_with_value_conversion_inside_comparison_doesnt_get_converted_twice();
#endif

    // Fails: Other unexpected exception from query execution EF-X605
    public override Task Where_conditional_bool_with_value_conversion_is_used()
        => SpecFails.ThrowsAsync<global::System.NotSupportedException>(() => base.Where_conditional_bool_with_value_conversion_is_used());

#if EF11
    public override Task Where_negated_bool_gets_converted_to_equality_when_value_conversion_is_used()
        => base.Where_negated_bool_gets_converted_to_equality_when_value_conversion_is_used();
#else
    public override Task Where_negated_bool_gets_converted_to_equality_when_value_conversion_is_used()
        => base.Where_negated_bool_gets_converted_to_equality_when_value_conversion_is_used();
#endif
    // </generated>

    public class CustomConvertersMongoFixture : CustomConvertersFixtureBase
    {
        private ITestStoreFactory? _testStoreFactory;

        protected override string StoreName { get; } = TestDatabaseNamer.GetUniqueDatabaseName("CustomConverters");

        public TestServer TestServer { get; private set; }

        public override async LifetimeTask InitializeAsync()
        {
            TestServer = await TestServer.GetOrInitializeTestServerAsync(MongoCondition.None);
            _testStoreFactory = new MongoTestStoreFactory(TestServer, pinDefaultQueryProvider: true);

            await base.InitializeAsync();
        }

        public override DbContextOptionsBuilder AddOptions(DbContextOptionsBuilder builder)
            => base.AddOptions(builder.ConfigureWarnings(w => w.Ignore(MongoEventId.ColumnAttributeWithTypeUsed)));

        protected override void OnModelCreating(ModelBuilder modelBuilder, DbContext context)
        {
            base.OnModelCreating(modelBuilder, context);
            MongoSpecModelHelpers.MapSingleKeysToId(modelBuilder, generateIntegerKeys: true);

            // EF-X300: inline conversion expressions on nullable properties build converters the provider rejects.
            modelBuilder.UnwrapNullableValueConverters();
        }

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
