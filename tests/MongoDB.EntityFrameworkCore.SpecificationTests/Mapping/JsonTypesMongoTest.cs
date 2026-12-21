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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.SpecificationTests.Utilities;

namespace MongoDB.EntityFrameworkCore.SpecificationTests.Mapping;

public class JsonTypesMongoTest
    : JsonTypesTestBase
{
    public JsonTypesMongoTest(NonSharedFixture fixture)
        : base(fixture)
    {
    }

    [ConditionalFact]
    public virtual void Check_all_tests_overridden()
        => TestHelpers.AssertAllMethodsOverridden(GetType());

#if EF11
    // Fails: new in the EF11 upstream package; asserts any failure until triaged. EF-X605
    public override Task Can_read_write_collection_of_TimeOnly_JSON_values(string expected)
        => SpecFails.ThrowsAsync(() => base.Can_read_write_collection_of_TimeOnly_JSON_values(expected));

    public override Task Can_read_write_collection_of_TimeSpan_JSON_values(string expected)
        => SpecFails.ThrowsAsync(() => base.Can_read_write_collection_of_TimeSpan_JSON_values(expected));

    public override Task Can_read_write_collection_of_nullable_TimeOnly_JSON_values(string expected)
        => SpecFails.ThrowsAsync(() => base.Can_read_write_collection_of_nullable_TimeOnly_JSON_values(expected));

    public override Task Can_read_write_collection_of_nullable_TimeSpan_JSON_values(string expected)
        => SpecFails.ThrowsAsync(() => base.Can_read_write_collection_of_nullable_TimeSpan_JSON_values(expected));
#endif

    // <generated>
    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_DateOnly_JSON_values(string value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_DateOnly_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_DateTimeOffset_JSON_values(string value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_DateTimeOffset_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_DateTime_JSON_values(string value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_DateTime_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_GUID_JSON_values(string value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_GUID_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_IP_address_JSON_values(string value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_IP_address_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_TimeOnly_JSON_values(string value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_TimeOnly_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_TimeSpan_JSON_values(string value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_TimeSpan_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_URI_JSON_values(string value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_URI_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_array_of_array_of_array_of_int_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_array_of_array_of_array_of_int_JSON_values(), "The 'int[][][]' property 'Int32ArrayArrayArrayType.Prop' could not be ");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_array_of_list_of_GUID_JSON_values(string expected)
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_array_of_list_of_GUID_JSON_values(expected), "The 'ICollection<Guid>[]' property 'GuidListArrayType.Prop' could not ");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_array_of_list_of_IPAddress_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_array_of_list_of_IPAddress_JSON_values(), "The 'Collection<IPAddress>[]' property 'IpAddressListArrayType.Prop' c");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_array_of_list_of_array_of_IPAddress_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_array_of_list_of_array_of_IPAddress_JSON_values(), "The 'List<IPAddress[]>[]' property 'IpAddressArrayListArrayType.Prop' ");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_array_of_list_of_array_of_string_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_array_of_list_of_array_of_string_JSON_values(), "The 'List<string[]>[]' property 'StringArrayListArrayType.Prop' could ");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_array_of_list_of_binary_JSON_values(string expected)
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_array_of_list_of_binary_JSON_values(expected), "The 'List<byte[]>[]' property 'BinaryListArrayType.Prop' could not be ");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_array_of_list_of_int_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_array_of_list_of_int_JSON_values(), "The 'IList<int>[]' property 'Int32ListArrayType.Prop' could not be map");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_array_of_list_of_string_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_array_of_list_of_string_JSON_values(), "The 'List<string>[]' property 'StringListArrayType.Prop' could not be ");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_array_of_list_of_ulong_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_array_of_list_of_ulong_JSON_values(), "The 'List<ulong>[]' property 'ULongListArrayType.Prop' could not be ma");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_binary_JSON_values(string value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_binary_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_binary_as_collection()
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_binary_as_collection(), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_bool_JSON_values(bool value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_bool_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_byte_JSON_values(byte value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_byte_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_byte_enum_JSON_values(global::Microsoft.EntityFrameworkCore.JsonTypesTestBase.EnumU8 value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_byte_enum_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_char_JSON_values(global::System.Char value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_char_JSON_values(value, json), "Object reference not set to an instance of an object.");

#if EF11
    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316 (new in the EF Core 11.0.0 package)
    public override void Can_read_write_collection_of_nullable_int_with_null_returning_converter(bool existingCollection)
        => SpecFails.Sync<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_int_with_null_returning_converter(existingCollection), "The 'List<int?>' property 'NullableInt32CollectionType.Int32' could");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316 (new in the EF Core 11.0.0 package)
    public override void Can_read_write_collection_of_nullable_struct_with_null_returning_converter(bool existingCollection)
        => SpecFails.Sync<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_struct_with_null_returning_converter(existingCollection), "The 'IList<DddId?>' property 'NullableDddIdCollectionType.DddId' could");
#endif

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_DateOnly_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_DateOnly_JSON_values(), "The 'IList<DateOnly>' property 'DateOnlyCollectionType.DateOnly' could");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_collection_of_DateOnly_values_with_converter_as_JSON_string()
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_collection_of_DateOnly_values_with_converter_as_JSON_string(), "Object reference not set to an instance of an object.");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_DateTimeOffset_JSON_values(string expected)
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_DateTimeOffset_JSON_values(expected), "The 'IList<DateTimeOffset>' property 'DateTimeOffsetCollectionType.Dat");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_DateTime_JSON_values(string expected)
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_DateTime_JSON_values(expected), "The 'IList<DateTime>' property 'DateTimeCollectionType.DateTime' could");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_collection_of_DateTime_values_with_converter_as_JSON_string()
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_collection_of_DateTime_values_with_converter_as_JSON_string(), "Object reference not set to an instance of an object.");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_GUID_JSON_values(string expected)
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_GUID_JSON_values(expected), "The 'IList<Guid>' property 'GuidCollectionType.Guid' could not be mapp");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_Guid_converted_to_bytes_JSON_values(string expected)
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_Guid_converted_to_bytes_JSON_values(expected), "The 'IList<Guid>' property 'GuidCollectionType.Guid' could not be mapp");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_IP_address_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_IP_address_JSON_values(), "The 'ReadOnlyCollection<IPAddress>' property 'IpAddressCollectionType.");

#if !EF11
    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_TimeOnly_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_TimeOnly_JSON_values(), "The 'IReadOnlyCollection<TimeOnly>' property 'TimeOnlyCollectionType.T");
#endif

#if !EF11
    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_TimeSpan_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_TimeSpan_JSON_values(), "The 'IList<TimeSpan>' property 'TimeSpanCollectionType.TimeSpan' could");
#endif

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_URI_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_URI_JSON_values(), "The 'List<Uri>' property 'UriCollectionType.Uri' could not be mapped b");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_binary_JSON_values(string expected)
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_binary_JSON_values(expected), "The 'IList<byte[]>' property 'BytesCollectionType.Bytes' could not be ");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_collection_of_binary_values_with_converter_as_JSON_string()
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_collection_of_binary_values_with_converter_as_JSON_string(), "Object reference not set to an instance of an object.");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_bool_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_bool_JSON_values(), "The 'IList<bool>' property 'BooleanCollectionType.Boolean' could not b");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_collection_of_bool_values_with_converter_as_JSON_string()
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_collection_of_bool_values_with_converter_as_JSON_string(), "Object reference not set to an instance of an object.");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_byte_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_byte_JSON_values(), "The 'List<byte>' property 'UInt8CollectionType.UInt8' could not be map");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_byte_enum_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_byte_enum_JSON_values(), "The 'IList<EnumU8>' property 'EnumU8CollectionType.EnumU8' could not b");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_char_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_char_JSON_values(), "The 'IList<char>' property 'CharacterCollectionType.Character' could n");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_collection_of_char_values_with_converter_as_JSON_string()
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_collection_of_char_values_with_converter_as_JSON_string(), "Object reference not set to an instance of an object.");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_decimal_JSON_values(string expected)
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_decimal_JSON_values(expected), "The 'decimal[]' property 'DecimalCollectionType.Decimal' could not be ");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_decimal_with_precision_and_scale_JSON_values(string expected)
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_decimal_with_precision_and_scale_JSON_values(expected), "The 'decimal[]' property 'DecimalCollectionType.Decimal' could not be ");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_double_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_double_JSON_values(), "The 'double[]' property 'DoubleCollectionType.Double' could not be map");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_collection_of_double_values_with_converter_as_JSON_string()
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_collection_of_double_values_with_converter_as_JSON_string(), "Object reference not set to an instance of an object.");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_float_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_float_JSON_values(), "The 'float[]' property 'FloatCollectionType.Float' could not be mapped");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_int_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_int_JSON_values(), "The 'ReadOnlyCollection<int>' property 'Int32CollectionType.Int32' cou");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_int_enum_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_int_enum_JSON_values(), "The 'List<Enum32>' property 'Enum32CollectionType.Enum32' could not be");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_collection_of_int_enum_values_with_converter_as_JSON_string()
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_collection_of_int_enum_values_with_converter_as_JSON_string(), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_collection_of_int_values_with_converter_as_JSON_string()
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_collection_of_int_values_with_converter_as_JSON_string(), "Object reference not set to an instance of an object.");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_int_with_converter_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_int_with_converter_JSON_values(), "The 'IList<DddId>' property 'DddIdCollectionType.DddId' could not be m");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_long_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_long_JSON_values(), "The 'IList<long>' property 'Int64CollectionType.Int64' could not be ma");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_long_enum_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_long_enum_JSON_values(), "The 'List<Enum64>' property 'Enum64CollectionType.Enum64' could not be");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_DateOnly_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_DateOnly_JSON_values(), "The 'IList<DateOnly?>' property 'NullableDateOnlyCollectionType.DateOn");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_collection_of_nullable_DateOnly_values_with_converter_as_JSON_string()
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_collection_of_nullable_DateOnly_values_with_converter_as_JSON_string(), "Object reference not set to an instance of an object.");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_DateTimeOffset_JSON_values(string expected)
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_DateTimeOffset_JSON_values(expected), "The 'IReadOnlyList<DateTimeOffset?>' property 'NullableDateTimeOffsetC");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_DateTime_JSON_values(string expected)
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_DateTime_JSON_values(expected), "The 'IList<DateTime?>' property 'NullableDateTimeCollectionType.DateTi");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_collection_of_nullable_DateTime_values_with_converter_as_JSON_string()
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_collection_of_nullable_DateTime_values_with_converter_as_JSON_string(), "Object reference not set to an instance of an object.");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_GUID_JSON_values(string expected)
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_GUID_JSON_values(expected), "The 'IList<Guid?>' property 'NullableGuidCollectionType.Guid' could no");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_IP_address_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_IP_address_JSON_values(), "The 'List<IPAddress>' property 'NullableIpAddressCollectionType.IpAddr");

#if !EF11
    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_TimeOnly_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_TimeOnly_JSON_values(), "The 'IReadOnlyList<TimeOnly?>' property 'NullableTimeOnlyCollectionTyp");
#endif

#if !EF11
    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_TimeSpan_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_TimeSpan_JSON_values(), "The 'IList<TimeSpan?>' property 'NullableTimeSpanCollectionType.TimeSp");
#endif

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_URI_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_URI_JSON_values(), "The 'List<Uri>' property 'NullableUriCollectionType.Uri' could not be ");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_binary_JSON_values(string expected)
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_binary_JSON_values(expected), "The 'IList<byte[]>' property 'NullableBytesCollectionType.Bytes' could");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_collection_of_nullable_binary_values_with_converter_as_JSON_string()
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_collection_of_nullable_binary_values_with_converter_as_JSON_string(), "Object reference not set to an instance of an object.");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_bool_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_bool_JSON_values(), "The 'ReadOnlyCollection<bool?>' property 'NullableBooleanCollectionTyp");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_collection_of_nullable_bool_values_with_converter_as_JSON_string()
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_collection_of_nullable_bool_values_with_converter_as_JSON_string(), "Object reference not set to an instance of an object.");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_byte_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_byte_JSON_values(), "The 'List<byte?>' property 'NullableUInt8CollectionType.UInt8' could n");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_byte_enum_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_byte_enum_JSON_values(), "The 'IList<EnumU8?>' property 'NullableEnumU8CollectionType.EnumU8' co");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_char_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_char_JSON_values(), "The 'IList<char?>' property 'NullableCharacterCollectionType.Character");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_collection_of_nullable_char_values_with_converter_as_JSON_string()
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_collection_of_nullable_char_values_with_converter_as_JSON_string(), "Object reference not set to an instance of an object.");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_decimal_JSON_values(string expected)
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_decimal_JSON_values(expected), "The 'decimal?[]' property 'NullableDecimalCollectionType.Decimal' coul");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_double_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_double_JSON_values(), "The 'double?[]' property 'NullableDoubleCollectionType.Double' could n");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_collection_of_nullable_double_values_with_converter_as_JSON_string()
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_collection_of_nullable_double_values_with_converter_as_JSON_string(), "Object reference not set to an instance of an object.");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_float_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_float_JSON_values(), "The 'float?[]' property 'NullableFloatCollectionType.Float' could not ");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_int_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_int_JSON_values(), "The 'List<int?>' property 'NullableInt32CollectionType.Int32' could no");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_int_enum_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_int_enum_JSON_values(), "The 'List<Enum32?>' property 'NullableEnum32CollectionType.Enum32' cou");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_collection_of_nullable_int_enum_values_with_converter_as_JSON_string()
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_collection_of_nullable_int_enum_values_with_converter_as_JSON_string(), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_collection_of_nullable_int_values_with_converter_as_JSON_string()
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_collection_of_nullable_int_values_with_converter_as_JSON_string(), "Object reference not set to an instance of an object.");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_int_with_converter_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_int_with_converter_JSON_values(), "The 'IList<DddId?>' property 'NullableDddIdCollectionType.DddId' could");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_long_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_long_JSON_values(), "The 'ReadOnlyCollection<long?>' property 'NullableInt64CollectionType.");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_long_enum_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_long_enum_JSON_values(), "The 'List<Enum64?>' property 'NullableEnum64CollectionType.Enum64' cou");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_physical_address_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_physical_address_JSON_values(), "The 'List<PhysicalAddress>' property 'NullablePhysicalAddressCollectio");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_sbyte_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_sbyte_JSON_values(), "The 'sbyte?[]' property 'NullableInt8CollectionType.Int8' could not be");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_sbyte_enum_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_sbyte_enum_JSON_values(), "The 'List<Enum8?>' property 'NullableEnum8CollectionType.Enum8' could ");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_collection_of_nullable_sbyte_values_with_converter_as_JSON_string()
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_collection_of_nullable_sbyte_values_with_converter_as_JSON_string(), "Object reference not set to an instance of an object.");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_short_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_short_JSON_values(), "The 'IReadOnlyCollection<short?>' property 'NullableInt16CollectionTyp");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_short_enum_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_short_enum_JSON_values(), "The 'List<Enum16?>' property 'NullableEnum16CollectionType.Enum16' cou");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_string_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_string_JSON_values(), "The 'IList<string>' property 'NullableStringCollectionType.String' cou");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_collection_of_nullable_string_values_with_converter_as_JSON_string()
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_collection_of_nullable_string_values_with_converter_as_JSON_string(), "Object reference not set to an instance of an object.");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_uint_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_uint_JSON_values(), "The 'List<uint?>' property 'NullableUInt32CollectionType.UInt32' could");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_uint_enum_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_uint_enum_JSON_values(), "The 'IList<EnumU32?>' property 'NullableEnumU32CollectionType.EnumU32'");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_ulong_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_ulong_JSON_values(), "The 'ObservableCollection<ulong?>' property 'NullableUInt64CollectionT");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_ulong_enum_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_ulong_enum_JSON_values(), "The 'IList<EnumU64?>' property 'NullableEnumU64CollectionType.EnumU64'");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_collection_of_nullable_ulong_enum_values_with_converter_as_JSON_string()
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_collection_of_nullable_ulong_enum_values_with_converter_as_JSON_string(), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_collection_of_nullable_ulong_values_with_converter_as_JSON_string()
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_collection_of_nullable_ulong_values_with_converter_as_JSON_string(), "Object reference not set to an instance of an object.");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_ushort_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_ushort_JSON_values(), "The 'Collection<ushort?>' property 'NullableUInt16CollectionType.UInt1");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_nullable_ushort_enum_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_nullable_ushort_enum_JSON_values(), "The 'IList<EnumU16?>' property 'NullableEnumU16CollectionType.EnumU16'");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_physical_address_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_physical_address_JSON_values(), "The 'List<PhysicalAddress>' property 'PhysicalAddressCollectionType.Ph");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_sbyte_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_sbyte_JSON_values(), "The 'sbyte[]' property 'Int8CollectionType.Int8' could not be mapped b");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_sbyte_enum_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_sbyte_enum_JSON_values(), "The 'List<Enum8>' property 'Enum8CollectionType.Enum8' could not be ma");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_collection_of_sbyte_values_with_converter_as_JSON_string()
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_collection_of_sbyte_values_with_converter_as_JSON_string(), "Object reference not set to an instance of an object.");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_short_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_short_JSON_values(), "The 'IReadOnlyCollection<short>' property 'Int16CollectionType.Int16' ");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_short_enum_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_short_enum_JSON_values(), "The 'List<Enum16>' property 'Enum16CollectionType.Enum16' could not be");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_string_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_string_JSON_values(), "The 'IReadOnlyCollection<string>' property 'StringCollectionType.Strin");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_collection_of_string_values_with_converter_as_JSON_string()
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_collection_of_string_values_with_converter_as_JSON_string(), "Object reference not set to an instance of an object.");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_uint_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_uint_JSON_values(), "The 'List<uint>' property 'UInt32CollectionType.UInt32' could not be m");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_uint_enum_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_uint_enum_JSON_values(), "The 'IList<EnumU32>' property 'EnumU32CollectionType.EnumU32' could no");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_ulong_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_ulong_JSON_values(), "The 'ObservableCollection<ulong>' property 'UInt64CollectionType.UInt6");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_ulong_enum_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_ulong_enum_JSON_values(), "The 'IList<EnumU64>' property 'EnumU64CollectionType.EnumU64' could no");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_collection_of_ulong_enum_values_with_converter_as_JSON_string()
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_collection_of_ulong_enum_values_with_converter_as_JSON_string(), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_collection_of_ulong_values_with_converter_as_JSON_string()
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_collection_of_ulong_values_with_converter_as_JSON_string(), "Object reference not set to an instance of an object.");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_ushort_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_ushort_JSON_values(), "The 'Collection<ushort>' property 'UInt16CollectionType.UInt16' could ");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_collection_of_ushort_enum_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_collection_of_ushort_enum_JSON_values(), "The 'IList<EnumU16>' property 'EnumU16CollectionType.EnumU16' could no");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_converted_type_JSON_values(int value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_converted_type_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_custom_converted_type_JSON_values(string value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_custom_converted_type_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_decimal_JSON_values(decimal value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_decimal_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_double_JSON_values(double value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_double_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_enum_char_converted_type_JSON_values(int value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_enum_char_converted_type_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_float_JSON_values(float value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_float_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_int_JSON_values(int value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_int_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_int_enum_JSON_values(global::Microsoft.EntityFrameworkCore.JsonTypesTestBase.Enum32 value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_int_enum_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_line_string()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_line_string(), "The 'LineString' property 'LineStringType.LineString' could not be map");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_line_string_as_GeoJson()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_line_string_as_GeoJson(), "The 'LineString' property 'LineStringType.LineString' could not be map");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_list_of_array_of_GUID_JSON_values(string expected)
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_list_of_array_of_GUID_JSON_values(expected), "The 'List<Guid[]>' property 'GuidArrayListType.Prop' could not be mapp");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_list_of_array_of_IPAddress_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_list_of_array_of_IPAddress_JSON_values(), "The 'ObservableCollection<IPAddress[]>' property 'IpAddressArrayListTy");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_list_of_array_of_binary_JSON_values(string expected)
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_list_of_array_of_binary_JSON_values(expected), "The 'IEnumerable<byte[][]>' property 'BinaryArrayListType.Prop' could ");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_list_of_array_of_int_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_list_of_array_of_int_JSON_values(), "The 'List<int[]>' property 'Int32ArrayListType.Prop' could not be mapp");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_list_of_array_of_list_of_IPAddress_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_list_of_array_of_list_of_IPAddress_JSON_values(), "The 'List<List<IPAddress>[]>' property 'IpAddressListArrayListType.Pro");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_list_of_array_of_list_of_array_of_binary_JSON_values(string expected)
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_list_of_array_of_list_of_array_of_binary_JSON_values(expected), "The 'List<List<byte[][]>[]>' property 'BinaryListArrayArrayListType.Pr");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_list_of_array_of_list_of_string_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_list_of_array_of_list_of_string_JSON_values(), "The 'List<List<string>[]>' property 'StringListArrayListType.Prop' cou");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_list_of_array_of_list_of_ulong_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_list_of_array_of_list_of_ulong_JSON_values(), "The 'List<List<ulong[]>>' property 'ULongListArrayListType.Prop' could");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_list_of_array_of_nullable_GUID_JSON_values(string expected)
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_list_of_array_of_nullable_GUID_JSON_values(expected), "The 'List<Guid?[]>' property 'NullableGuidArrayListType.Prop' could no");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_list_of_array_of_nullable_int_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_list_of_array_of_nullable_int_JSON_values(), "The 'List<int?[]>' property 'NullableInt32ArrayListType.Prop' could no");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_list_of_array_of_nullable_ulong_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_list_of_array_of_nullable_ulong_JSON_values(), "The 'List<ulong?[]>' property 'NullableULongArrayListType.Prop' could ");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_list_of_array_of_string_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_list_of_array_of_string_JSON_values(), "The 'List<string[]>' property 'StringArrayListType.Prop' could not be ");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_list_of_array_of_ulong_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_list_of_array_of_ulong_JSON_values(), "The 'List<ulong[]>' property 'ULongArrayListType.Prop' could not be ma");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_list_of_list_of_list_of_int_JSON_values()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_list_of_list_of_list_of_int_JSON_values(), "The 'List<List<List<int>>>' property 'Int32ListListListType.Prop' coul");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_long_JSON_values(long value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_long_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_long_enum_JSON_values(global::Microsoft.EntityFrameworkCore.JsonTypesTestBase.Enum64 value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_long_enum_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_multi_line_string()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_multi_line_string(), "The 'MultiLineString' property 'MultiLineStringType.MultiLineString' c");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_multi_line_string_as_GeoJson()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_multi_line_string_as_GeoJson(), "The 'MultiLineString' property 'MultiLineStringType.MultiLineString' c");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_DateOnly_JSON_values(string? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_DateOnly_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_DateOnly_as_string_JSON_values(string? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_DateOnly_as_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_DateTimeOffset_JSON_values(string? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_DateTimeOffset_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_DateTimeOffset_as_string_JSON_values(string? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_DateTimeOffset_as_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_DateTime_JSON_values(string? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_DateTime_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_DateTime_as_string_JSON_values(string? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_DateTime_as_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_GUID_JSON_values(string? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_GUID_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_IP_address_JSON_values(string? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_IP_address_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_IP_address_as_string_JSON_values(string? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_IP_address_as_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_TimeOnly_JSON_values(string? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_TimeOnly_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_TimeOnly_as_string_JSON_values(string? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_TimeOnly_as_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_TimeSpan_JSON_values(string? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_TimeSpan_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_TimeSpan_as_string_JSON_values(string? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_TimeSpan_as_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_URI_JSON_values(string? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_URI_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_URI_as_string_JSON_values(string? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_URI_as_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_as_string_GUID_JSON_values(string? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_as_string_GUID_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_binary_JSON_values(string? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_binary_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_binary_as_string_JSON_values(string? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_binary_as_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_bool_JSON_values(bool? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_bool_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_bool_as_string_JSON_values(bool? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_bool_as_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_byte_JSON_values(byte? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_byte_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_byte_as_string_JSON_values(byte? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_byte_as_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_byte_enum_JSON_values(object? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_byte_enum_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_byte_enum_as_string_JSON_values(object? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_byte_enum_as_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_char_JSON_values(global::System.Char? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_char_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_char_as_string_JSON_values(global::System.Char? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_char_as_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_converted_type_JSON_values(int? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_converted_type_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_decimal_JSON_values(string? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_decimal_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_decimal_as_string_JSON_values(string? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_decimal_as_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_double_JSON_values(double? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_double_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_double_as_string_JSON_values(double? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_double_as_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_float_JSON_values(float? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_float_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_float_as_string_JSON_values(float? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_float_as_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_int_JSON_values(int? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_int_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_int_as_string_JSON_values(int? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_int_as_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_int_enum_JSON_values(object? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_int_enum_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_int_enum_as_string_JSON_values(object? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_int_enum_as_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_nullable_line_string()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_nullable_line_string(), "The 'LineString' property 'NullableLineStringType.LineString' could no");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_nullable_line_string_as_GeoJson()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_nullable_line_string_as_GeoJson(), "The 'LineString' property 'NullableLineStringType.LineString' could no");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_long_JSON_values(long? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_long_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_long_as_string_JSON_values(long? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_long_as_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_long_enum_JSON_values(object? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_long_enum_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_long_enum_as_string_JSON_values(object? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_long_enum_as_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_nullable_multi_line_string()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_nullable_multi_line_string(), "The 'MultiLineString' property 'NullableMultiLineStringType.MultiLineS");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_nullable_multi_line_string_as_GeoJson()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_nullable_multi_line_string_as_GeoJson(), "The 'MultiLineString' property 'NullableMultiLineStringType.MultiLineS");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_physical_address_JSON_values(string? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_physical_address_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_physical_address_as_string_JSON_values(string? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_physical_address_as_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_nullable_point()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_nullable_point(), "The 'Point' property 'NullablePointType.Point' could not be mapped bec");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_nullable_point_as_GeoJson()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_nullable_point_as_GeoJson(), "The 'Point' property 'NullablePointType.Point' could not be mapped bec");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_nullable_polygon()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_nullable_polygon(), "The 'Polygon' property 'NullablePolygonType.Polygon' could not be mapp");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_nullable_polygon_as_GeoJson()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_nullable_polygon_as_GeoJson(), "The 'Polygon' property 'NullablePolygonType.Polygon' could not be mapp");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_sbyte_JSON_values(global::System.SByte? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_sbyte_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_sbyte_as_string_JSON_values(global::System.SByte? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_sbyte_as_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_sbyte_enum_JSON_values(object? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_sbyte_enum_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_sbyte_enum_as_string_JSON_values(object? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_sbyte_enum_as_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_short_JSON_values(short? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_short_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_short_as_string_JSON_values(short? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_short_as_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_short_enum_JSON_values(object? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_short_enum_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_short_enum_as_string_JSON_values(object? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_short_enum_as_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_string_JSON_values(string? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_string_as_string_JSON_values(string? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_string_as_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_uint_JSON_values(global::System.UInt32? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_uint_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_uint_as_string_JSON_values(global::System.UInt32? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_uint_as_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_uint_enum_JSON_values(object? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_uint_enum_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_uint_enum_as_string_JSON_values(object? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_uint_enum_as_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_ulong_JSON_values(global::System.UInt64? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_ulong_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_ulong_as_string_JSON_values(global::System.UInt64? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_ulong_as_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_ulong_enum_JSON_values(object? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_ulong_enum_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_ulong_enum_as_string_JSON_values(object? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_ulong_enum_as_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_ushort_JSON_values(global::System.UInt16? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_ushort_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_ushort_as_string_JSON_values(global::System.UInt16? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_ushort_as_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_ushort_enum_JSON_values(object? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_ushort_enum_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails (some data rows): NullReferenceException in JSON type round-trip (not triaged) EF-X317
    public override Task Can_read_write_nullable_ushort_enum_as_string_JSON_values(object? value, string json)
        => SpecFails.AsyncSomeRows<global::System.NullReferenceException>(() => base.Can_read_write_nullable_ushort_enum_as_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_physical_address_JSON_values(string value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_physical_address_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_point()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_point(), "The 'Point' property 'PointType.Point' could not be mapped because the");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_point_as_GeoJson()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_point_as_GeoJson(), "The 'Point' property 'PointType.Point' could not be mapped because the");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_point_with_M()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_point_with_M(), "The 'Point' property 'PointMType.PointM' could not be mapped because t");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_point_with_M_as_GeoJson()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_point_with_M_as_GeoJson(), "The 'Point' property 'PointMType.PointM' could not be mapped because t");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_point_with_Z()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_point_with_Z(), "The 'Point' property 'PointZType.PointZ' could not be mapped because t");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_point_with_Z_and_M()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_point_with_Z_and_M(), "The 'Point' property 'PointZMType.PointZM' could not be mapped because");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_point_with_Z_and_M_as_GeoJson()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_point_with_Z_and_M_as_GeoJson(), "The 'Point' property 'PointZMType.PointZM' could not be mapped because");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_point_with_Z_as_GeoJson()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_point_with_Z_as_GeoJson(), "The 'Point' property 'PointZType.PointZ' could not be mapped because t");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_polygon()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_polygon(), "The 'Polygon' property 'PolygonType.Polygon' could not be mapped becau");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_polygon_as_GeoJson()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_polygon_as_GeoJson(), "The 'Polygon' property 'PolygonType.Polygon' could not be mapped becau");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_polygon_typed_as_geometry()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_polygon_typed_as_geometry(), "The 'Geometry' property 'GeometryType.Geometry' could not be mapped be");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_polygon_typed_as_geometry_as_GeoJson()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_polygon_typed_as_geometry_as_GeoJson(), "The 'Geometry' property 'GeometryType.Geometry' could not be mapped be");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_polygon_typed_as_nullable_geometry()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_polygon_typed_as_nullable_geometry(), "The 'Geometry' property 'NullableGeometryType.Geometry' could not be m");

    // Fails: Property type (collection of non-primitive/exotic element, geometry) cannot be mapped by the provider EF-X316
    public override Task Can_read_write_polygon_typed_as_nullable_geometry_as_GeoJson()
        => SpecFails.Async<global::System.InvalidOperationException>(() => base.Can_read_write_polygon_typed_as_nullable_geometry_as_GeoJson(), "The 'Geometry' property 'NullableGeometryType.Geometry' could not be m");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_sbyte_JSON_values(global::System.SByte value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_sbyte_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_sbyte_enum_JSON_values(global::Microsoft.EntityFrameworkCore.JsonTypesTestBase.Enum8 value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_sbyte_enum_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_short_JSON_values(short value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_short_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_short_enum_JSON_values(global::Microsoft.EntityFrameworkCore.JsonTypesTestBase.Enum16 value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_short_enum_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_string_JSON_values(string value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_string_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_uint_JSON_values(global::System.UInt32 value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_uint_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_uint_enum_JSON_values(global::Microsoft.EntityFrameworkCore.JsonTypesTestBase.EnumU32 value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_uint_enum_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_ulong_JSON_values(global::System.UInt64 value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_ulong_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_ulong_enum_JSON_values(global::Microsoft.EntityFrameworkCore.JsonTypesTestBase.EnumU64 value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_ulong_enum_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_ushort_JSON_values(global::System.UInt16 value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_ushort_JSON_values(value, json), "Object reference not set to an instance of an object.");

    // Fails: the Mongo type mapping has no JsonValueReaderWriter, so JsonTypesTestBase throws NullReferenceException EF-X317
    public override Task Can_read_write_ushort_enum_JSON_values(global::Microsoft.EntityFrameworkCore.JsonTypesTestBase.EnumU16 value, string json)
        => SpecFails.Async<global::System.NullReferenceException>(() => base.Can_read_write_ushort_enum_JSON_values(value, json), "Object reference not set to an instance of an object.");
    // </generated>

    private ITestStoreFactory? _testStoreFactory;

#if EF11
    protected override ITestStoreFactory NonSharedTestStoreFactory
#else
    protected override ITestStoreFactory TestStoreFactory
#endif
        => _testStoreFactory!;

#if EF11
    protected override string NonSharedStoreName { get; } = TestDatabaseNamer.GetUniqueDatabaseName("JsonTypes");
#else
    protected override string StoreName { get; } = TestDatabaseNamer.GetUniqueDatabaseName("JsonTypes");
#endif

    public override async LifetimeTask InitializeAsync()
    {
        var server = await TestServer.GetOrInitializeTestServerAsync(MongoCondition.None);
        _testStoreFactory = new MongoTestStoreFactory(server, pinDefaultQueryProvider: true);

        await base.InitializeAsync();
    }
}
