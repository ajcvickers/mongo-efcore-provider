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
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.EntityFrameworkCore.Serializers;
using MongoDB.EntityFrameworkCore.Storage;

namespace MongoDB.EntityFrameworkCore.UnitTests.Serializers;

/// <summary>
/// A class-map serializer the factory builds for a POCO (a DTO, an anonymous type, a complex value's member) must get the
/// serializers of its own POCO members from the factory too, not from the driver's registry: the registry's answer for a POCO is
/// its class-map fallback, which registers a global class map. Every type below is used by one test only, so
/// <see cref="BsonClassMap.IsClassMapRegistered"/> says whether the driver's fallback ever ran for it.
/// </summary>
public class BsonSerializerFactoryClassMapMemberTests
{
    private static BsonDocument Serialize(IBsonSerializer serializer, object value)
    {
        var document = new BsonDocument();
        using (var writer = new BsonDocumentWriter(document))
        {
            writer.WriteStartDocument();
            writer.WriteName("v");
            serializer.Serialize(BsonSerializationContext.CreateRoot(writer), value);
            writer.WriteEndDocument();
        }

        return document;
    }

    private static object Deserialize(IBsonSerializer serializer, BsonDocument document)
    {
        using var reader = new BsonDocumentReader(document);
        reader.ReadStartDocument();
        reader.ReadName();
        var value = serializer.Deserialize(BsonDeserializationContext.CreateRoot(reader));
        reader.ReadEndDocument();
        return value;
    }

    private class NestedTag { public string Text { get; set; } = ""; }
    private class NestedLicense { public NestedTag Tag { get; set; } = new(); public int Number { get; set; } }

    [Fact]
    public void A_poco_member_is_serialized_without_the_drivers_class_map_fallback()
    {
        var serializer = BsonSerializerFactory.CreateTypeSerializer(typeof(NestedLicense));

        var document = Serialize(serializer, new NestedLicense { Tag = new NestedTag { Text = "t" }, Number = 3 });
        var back = (NestedLicense)Deserialize(serializer, document);

        Assert.Equal("""{ "v" : { "Tag" : { "Text" : "t" }, "Number" : 3 } }""", document.ToString());
        Assert.Equal("t", back.Tag.Text);
        Assert.Equal(3, back.Number);
        Assert.False(BsonClassMap.IsClassMapRegistered(typeof(NestedTag)));
        Assert.False(BsonClassMap.IsClassMapRegistered(typeof(NestedLicense)));
    }

    private struct OptionalPart { public int X { get; set; } }
    private class HasOptionalStruct { public OptionalPart? Part { get; set; } }

    [Fact]
    public void A_nullable_struct_poco_member_is_serialized_without_the_fallback()
    {
        var serializer = BsonSerializerFactory.CreateTypeSerializer(typeof(HasOptionalStruct));

        var document = Serialize(serializer, new HasOptionalStruct { Part = new OptionalPart { X = 4 } });
        var back = (HasOptionalStruct)Deserialize(serializer, document);
        var none = (HasOptionalStruct)Deserialize(serializer, Serialize(serializer, new HasOptionalStruct()));

        Assert.Equal("""{ "v" : { "Part" : { "X" : 4 } } }""", document.ToString());
        Assert.Equal(4, back.Part!.Value.X);
        Assert.Null(none.Part);
        Assert.False(BsonClassMap.IsClassMapRegistered(typeof(OptionalPart)));
    }

    private class ListItem { public string Name { get; set; } = ""; }
    private class ArrayItem { public string Name { get; set; } = ""; }
    private class DictionaryItem { public string Name { get; set; } = ""; }

    private class HasCollections
    {
        public List<ListItem> List { get; set; } = [];
        public ArrayItem[] Array { get; set; } = [];
        public Dictionary<string, DictionaryItem> Dictionary { get; set; } = [];
    }

    [Fact]
    public void Collections_arrays_and_dictionaries_of_pocos_are_serialized_without_the_fallback()
    {
        var serializer = BsonSerializerFactory.CreateTypeSerializer(typeof(HasCollections));
        var value = new HasCollections
        {
            List = [new ListItem { Name = "l" }],
            Array = [new ArrayItem { Name = "a" }],
            Dictionary = new() { ["k"] = new DictionaryItem { Name = "d" } }
        };

        var document = Serialize(serializer, value);
        var back = (HasCollections)Deserialize(serializer, document);

        Assert.Equal(
            """{ "v" : { "List" : [{ "Name" : "l" }], "Array" : [{ "Name" : "a" }], "Dictionary" : { "k" : { "Name" : "d" } } } }""",
            document.ToString());
        Assert.Equal("l", back.List[0].Name);
        Assert.Equal("a", back.Array[0].Name);
        Assert.Equal("d", back.Dictionary["k"].Name);
        Assert.False(BsonClassMap.IsClassMapRegistered(typeof(ListItem)), "list item");
        Assert.False(BsonClassMap.IsClassMapRegistered(typeof(ArrayItem)), "array item");
        Assert.False(BsonClassMap.IsClassMapRegistered(typeof(DictionaryItem)), "dictionary item");
    }

    private class ThreeLevelsInner { public int Deep { get; set; } }
    private class ThreeLevelsMiddle { public ThreeLevelsInner Inner { get; set; } = new(); }
    private class ThreeLevelsOuter { public ThreeLevelsMiddle Middle { get; set; } = new(); }

    [Fact]
    public void Poco_members_are_followed_to_any_depth()
    {
        var serializer = BsonSerializerFactory.CreateTypeSerializer(typeof(ThreeLevelsOuter));

        var document = Serialize(serializer, new ThreeLevelsOuter { Middle = new() { Inner = new() { Deep = 7 } } });
        var back = (ThreeLevelsOuter)Deserialize(serializer, document);

        Assert.Equal(7, back.Middle.Inner.Deep);
        Assert.False(BsonClassMap.IsClassMapRegistered(typeof(ThreeLevelsMiddle)));
        Assert.False(BsonClassMap.IsClassMapRegistered(typeof(ThreeLevelsInner)));
    }

    private class RegisteredNested { public string Text { get; set; } = ""; }
    private class HasRegisteredNested { public RegisteredNested Nested { get; set; } = new(); }

    [Fact]
    public void A_class_map_the_application_registered_for_a_member_type_is_honored()
    {
        BsonClassMap.RegisterClassMap<RegisteredNested>(cm =>
        {
            cm.AutoMap();
            cm.GetMemberMap(c => c.Text).SetElementName("text_from_the_application");
        });
        var serializer = BsonSerializerFactory.CreateTypeSerializer(typeof(HasRegisteredNested));

        var document = Serialize(serializer, new HasRegisteredNested { Nested = new RegisteredNested { Text = "x" } });

        Assert.Equal("""{ "v" : { "Nested" : { "text_from_the_application" : "x" } } }""", document.ToString());
    }

    private class AttributedElement { public string Text { get; set; } = ""; }

    private class UpperCaseSerializer : SerializerBase<AttributedElement>
    {
        public override AttributedElement Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args)
            => new() { Text = context.Reader.ReadString().ToLowerInvariant() };

        public override void Serialize(BsonSerializationContext context, BsonSerializationArgs args, AttributedElement value)
            => context.Writer.WriteString(value.Text.ToUpperInvariant());
    }

    private class HasAttributedMember
    {
        [BsonSerializer(typeof(UpperCaseSerializer))]
        public AttributedElement Element { get; set; } = new();
    }

    [Fact]
    public void A_member_with_a_BsonSerializer_attribute_keeps_that_serializer()
    {
        var serializer = BsonSerializerFactory.CreateTypeSerializer(typeof(HasAttributedMember));

        var document = Serialize(serializer, new HasAttributedMember { Element = new AttributedElement { Text = "shout" } });

        Assert.Equal("""{ "v" : { "Element" : "SHOUT" } }""", document.ToString());
    }

    private class RecursiveNode
    {
        public string Name { get; set; } = "";
        public RecursiveNode? Next { get; set; }
    }

    [Fact]
    public void A_recursive_poco_still_round_trips()
    {
        var serializer = BsonSerializerFactory.CreateTypeSerializer(typeof(RecursiveNode));

        var document = Serialize(serializer, new RecursiveNode { Name = "a", Next = new RecursiveNode { Name = "b" } });
        var back = (RecursiveNode)Deserialize(serializer, document);

        Assert.Equal("""{ "v" : { "Name" : "a", "Next" : { "Name" : "b", "Next" : null } } }""", document.ToString());
        Assert.Equal("b", back.Next!.Name);
    }

    private class HasObjectAndBsonMembers
    {
        public object? Boxed { get; set; }
        public BsonDocument? Raw { get; set; }
    }

    [Fact]
    public void Object_and_Bson_members_stay_with_the_drivers_own_serializers()
    {
        var serializer = BsonSerializerFactory.CreateTypeSerializer(typeof(HasObjectAndBsonMembers));

        var document = Serialize(serializer, new HasObjectAndBsonMembers { Boxed = 5, Raw = new BsonDocument("a", 1) });
        var back = (HasObjectAndBsonMembers)Deserialize(serializer, document);

        Assert.Equal("""{ "v" : { "Boxed" : 5, "Raw" : { "a" : 1 } } }""", document.ToString());
        Assert.Equal(5, back.Boxed);
        Assert.Equal(new BsonDocument("a", 1), back.Raw);
    }

    // Tuples: a needle of tuples is written as arrays, as the driver's own tuple serializers write them.

    private static void AssertTupleMatchesTheDriver<T>(T value)
        where T : notnull
    {
        var ours = BsonSerializerFactory.CreateTupleSerializer(typeof(T));
        var drivers = BsonSerializer.LookupSerializer(typeof(T));

        Assert.Equal(Serialize(drivers, value), Serialize(ours, value));
        Assert.Equal(value, Deserialize(ours, Serialize(drivers, value)));
    }

    [Fact]
    public void A_ValueTuple_serializer_writes_the_same_array_as_the_drivers()
        => AssertTupleMatchesTheDriver((1, "a", true, 4L));

    [Fact]
    public void A_Tuple_serializer_writes_the_same_array_as_the_drivers()
        => AssertTupleMatchesTheDriver(Tuple.Create(1, "a"));

    [Fact]
    public void A_tuple_serializer_takes_its_items_from_the_factory_including_pocos()
    {
        var type = typeof(ValueTuple<NestedTuplePoco, int>);
        var ours = BsonSerializerFactory.CreateTupleSerializer(type);

        var document = Serialize(ours, (new NestedTuplePoco { Text = "t" }, 2));

        Assert.Equal("""{ "v" : [{ "Text" : "t" }, 2] }""", document.ToString());
        Assert.False(BsonClassMap.IsClassMapRegistered(typeof(NestedTuplePoco)));
    }

    private class NestedTuplePoco { public string Text { get; set; } = ""; }

    [Fact]
    public void A_tuple_of_eight_items_nests_the_rest_as_the_drivers_serializer_does()
        => AssertTupleMatchesTheDriver((1, 2, 3, 4, 5, 6, 7, 8));

    [Theory]
    [InlineData(typeof(string))]
    [InlineData(typeof(int))]
    [InlineData(typeof(NestedTag))]
    public void A_type_that_is_not_a_tuple_is_refused(Type type)
        => Assert.Throws<NotSupportedException>(() => BsonSerializerFactory.CreateTupleSerializer(type));
}
