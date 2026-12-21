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


using System;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ModelBuilding;
using Xunit.Sdk;

namespace MongoDB.EntityFrameworkCore.SpecificationTests.Metadata.ModelBuilding;

public class MongoModelBuilderGenericTest : MongoModelBuilderTest
{
    public class MongoGenericComplexType(MongoModelBuilderFixture fixture) : MongoComplexType(fixture)
    {
        protected override TestModelBuilder CreateModelBuilder(Action<ModelConfigurationBuilder>? configure = null)
            => new GenericTestModelBuilder(Fixture, configure);

#if EF11
        public override void Properties_can_set_row_version()
        {
            // Fails: Concurrency token inside a complex type is refused by model validation #34
            global::MongoDB.EntityFrameworkCore.SpecificationTests.Query.MongoSpecTestHelpers.AssertKnownGap(() => base.Properties_can_set_row_version());
        }
#endif

#if EF11
        public override void Chained_primitive_collection_lambda_configures_nested_collection()
        {
            // Fails: Primitive collection property type not mappable by the provider #35
            global::MongoDB.EntityFrameworkCore.SpecificationTests.Query.MongoSpecTestHelpers.AssertKnownGap(() => base.Chained_primitive_collection_lambda_configures_nested_collection());
        }
#endif

        public override void Can_set_complex_property_annotation()
        {
            // Fails: Complex property annotation message differs #35
            global::MongoDB.EntityFrameworkCore.SpecificationTests.Query.MongoSpecTestHelpers.AssertKnownGap(() => base.Can_set_complex_property_annotation(), typeof(global::Xunit.Sdk.EqualException));
        }

        public override void Access_mode_can_be_overridden_at_entity_and_property_levels()
        {
            // Fails: Primitive collection property type not mappable by the provider #35
            global::MongoDB.EntityFrameworkCore.SpecificationTests.Query.MongoSpecTestHelpers.AssertKnownGap(() => base.Access_mode_can_be_overridden_at_entity_and_property_levels());
        }

        public override void Primitive_collections_can_have_field_set()
        {
            // Fails: Primitive collection property type not mappable by the provider #35
            global::MongoDB.EntityFrameworkCore.SpecificationTests.Query.MongoSpecTestHelpers.AssertKnownGap(() => base.Primitive_collections_can_have_field_set());
        }

        public override void Can_call_PrimitiveCollection_on_a_field()
        {
            // Fails: Primitive collection property type not mappable by the provider #35
            global::MongoDB.EntityFrameworkCore.SpecificationTests.Query.MongoSpecTestHelpers.AssertKnownGap(() => base.Can_call_PrimitiveCollection_on_a_field());
        }

        public override void Can_call_Property_on_a_field()
        {
            // Fails: Model builder fixture reuses one owned type under several navigations #35
            global::MongoDB.EntityFrameworkCore.SpecificationTests.Query.MongoSpecTestHelpers.AssertKnownGap(() => base.Can_call_Property_on_a_field());
        }

        public override void Can_ignore_a_field()
        {
            // Fails: Model builder fixture reuses one owned type under several navigations #35
            global::MongoDB.EntityFrameworkCore.SpecificationTests.Query.MongoSpecTestHelpers.AssertKnownGap(() => base.Can_ignore_a_field());
        }

        public override void IEnumerable_properties_with_value_converter_set_are_not_discovered_as_complex_properties()
        {
            // Fails: Model builder fixture reuses one owned type under several navigations #35
            global::MongoDB.EntityFrameworkCore.SpecificationTests.Query.MongoSpecTestHelpers.AssertKnownGap(() => base.IEnumerable_properties_with_value_converter_set_are_not_discovered_as_complex_properties());
        }

        public override void Properties_can_be_ignored()
        {
            // Fails: Model builder fixture reuses one owned type under several navigations #35
            global::MongoDB.EntityFrameworkCore.SpecificationTests.Query.MongoSpecTestHelpers.AssertKnownGap(() => base.Properties_can_be_ignored());
        }

        public override void Properties_can_have_field_set()
        {
            // Fails: Model builder fixture reuses one owned type under several navigations #35
            global::MongoDB.EntityFrameworkCore.SpecificationTests.Query.MongoSpecTestHelpers.AssertKnownGap(() => base.Properties_can_have_field_set());
        }

        public override void Properties_can_have_value_converter_configured_by_type()
        {
            // Fails: Model builder fixture reuses one owned type under several navigations #35
            global::MongoDB.EntityFrameworkCore.SpecificationTests.Query.MongoSpecTestHelpers.AssertKnownGap(() => base.Properties_can_have_value_converter_configured_by_type());
        }

        public override void Value_converter_type_is_checked()
        {
            // Fails: Model builder fixture reuses one owned type under several navigations #35
            global::MongoDB.EntityFrameworkCore.SpecificationTests.Query.MongoSpecTestHelpers.AssertKnownGap(() => base.Value_converter_type_is_checked());
        }
    }

#if EF10
    public class MongoGenericComplexCollection(MongoModelBuilderFixture fixture) : MongoComplexCollection(fixture)
    {
        protected override TestModelBuilder CreateModelBuilder(Action<ModelConfigurationBuilder>? configure = null)
            => new GenericTestModelBuilder(Fixture, configure);

        public override void Can_set_complex_property_annotation()
        {
            // Fails: Complex property annotation message differs #35
            global::MongoDB.EntityFrameworkCore.SpecificationTests.Query.MongoSpecTestHelpers.AssertKnownGap(() => base.Can_set_complex_property_annotation(), typeof(global::Xunit.Sdk.EqualException));
        }

        public override void Properties_can_be_ignored()
        {
            // Fails: Model builder fixture reuses one owned type under several navigations #35
            global::MongoDB.EntityFrameworkCore.SpecificationTests.Query.MongoSpecTestHelpers.AssertKnownGap(() => base.Properties_can_be_ignored());
        }

        public override void Properties_can_have_field_set()
        {
            // Fails: Model builder fixture reuses one owned type under several navigations #35
            global::MongoDB.EntityFrameworkCore.SpecificationTests.Query.MongoSpecTestHelpers.AssertKnownGap(() => base.Properties_can_have_field_set());
        }

        public override void Value_converter_type_is_checked()
        {
            // Fails: Model builder fixture reuses one owned type under several navigations #35
            global::MongoDB.EntityFrameworkCore.SpecificationTests.Query.MongoSpecTestHelpers.AssertKnownGap(() => base.Value_converter_type_is_checked());
        }
    }
#endif
}

