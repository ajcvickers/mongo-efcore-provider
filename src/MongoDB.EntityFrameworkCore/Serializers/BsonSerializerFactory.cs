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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Bson.Serialization.Options;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Metadata;
using MongoDB.EntityFrameworkCore.Query;

namespace MongoDB.EntityFrameworkCore.Serializers;

/// <summary>
/// Provides the correct <see cref="IBsonSerializer"/> for a given entity, property or CLR type.
/// </summary>
public sealed class BsonSerializerFactory
{
    private static readonly Type[] SupportedDictionaryTypes =
        [typeof(Dictionary<,>), typeof(IDictionary<,>), typeof(IReadOnlyDictionary<,>), typeof(ReadOnlyDictionary<,>)];

    private static bool SupportsDictionary(Type type)
        => type.IsGenericType && SupportedDictionaryTypes.Contains(type.GetGenericTypeDefinition());

    // Mirrors what GetCollectionSerializer accepts: Memory<>/ReadOnlyMemory<> (not IEnumerable) plus anything
    // enumerable. Keeps non-collection generic types (e.g. anonymous types) off the collection path.
    internal static bool IsSupportedCollectionType(Type type)
        => type.TryGetItemType(typeof(Memory<>)) != null
           || type.TryGetItemType(typeof(ReadOnlyMemory<>)) != null
           || typeof(System.Collections.IEnumerable).IsAssignableFrom(type);

    private static readonly BinaryVectorSerializer<BinaryVectorFloat32, float> BinaryVectorFloat32Serializer
        = new(BinaryVectorDataType.Float32);

    private static readonly BinaryVectorSerializer<BinaryVectorInt8, sbyte> BinaryVectorInt8Serializer
        = new(BinaryVectorDataType.Int8);

    private static readonly BinaryVectorSerializer<BinaryVectorPackedBit, byte> BinaryVectorPackedBitSerializer
        = new(BinaryVectorDataType.PackedBit);

    private readonly ConcurrentDictionary<IReadOnlyEntityType, IBsonSerializer> _entitySerializersCache = new();

    internal IBsonSerializer GetEntitySerializer(IReadOnlyEntityType entityType) =>
        _entitySerializersCache.GetOrAdd(entityType, CreateEntitySerializer);

    internal IBsonSerializer CreateEntitySerializer(IReadOnlyEntityType entityType) =>
        CreateGenericSerializer(typeof(EntitySerializer<>), [entityType.ClrType], entityType, this);

    // Keyed by IReadOnlyComplexType, NOT by CLR type: EF gives every complex property its own complex type, so one
    // CLR type used at two paths (Home and Work, both Address) is two IReadOnlyComplexType instances that can carry
    // different element names and leaf configuration. Keying by CLR type would make the second path answer member
    // lookups with the first path's element names.
    private readonly ConcurrentDictionary<IReadOnlyComplexType, IBsonSerializer> _complexTypeSerializersCache = new();

    // Property-level serializer (the element serializer itself, or the Nullable<>/collection serializer wrapping it).
    // A complex type belongs to exactly one complex property (IReadOnlyComplexType.ComplexProperty), so this is
    // equally a per-complex-type cache; it is keyed by the property because that is what the wrapper depends on.
    private readonly ConcurrentDictionary<IReadOnlyComplexProperty, IBsonSerializer> _complexPropertySerializersCache = new();

    /// <summary>
    /// The serializer for one value of <paramref name="complexType"/> (one subdocument), answering member lookups for
    /// its leaf and nested complex properties.
    /// </summary>
    internal IBsonSerializer GetComplexTypeSerializer(IReadOnlyComplexType complexType)
        => _complexTypeSerializersCache.GetOrAdd(complexType, CreateComplexTypeSerializer);

    private IBsonSerializer CreateComplexTypeSerializer(IReadOnlyComplexType complexType)
        => CreateGenericSerializer(typeof(ComplexTypeSerializer<>), [complexType.ClrType], complexType, this);

    /// <summary>
    /// The serializer for the value of <paramref name="complexProperty"/>: the complex-type serializer for a single
    /// complex property (wrapped in <see cref="NullableSerializer{T}"/> for an optional struct), or a collection
    /// serializer over it for a complex collection.
    /// </summary>
    internal IBsonSerializer GetComplexPropertySerializer(IReadOnlyComplexProperty complexProperty)
        => _complexPropertySerializersCache.GetOrAdd(complexProperty, CreateComplexPropertySerializer);

    private IBsonSerializer CreateComplexPropertySerializer(IReadOnlyComplexProperty complexProperty)
    {
        var elementSerializer = GetComplexTypeSerializer(complexProperty.ComplexType);
        var type = complexProperty.ClrType;

        if (complexProperty.IsEmbeddedCollection())
        {
            if (type.IsArray)
            {
                return GetArraySerializer(type, WrapNullable(type.GetElementType()!, elementSerializer));
            }

            var itemType = type.TryGetItemType(typeof(IEnumerable<>))
                           ?? throw new NotSupportedException(ComplexTypeRefusals.UnsupportedComplexCollectionType(type.ShortDisplayName()));
            return GetCollectionSerializer(type, WrapNullable(itemType, elementSerializer));
        }

        return WrapNullable(type, elementSerializer);

        // An optional struct complex property (Pt?) or a collection of them is typed Nullable<Pt>; the complex type
        // itself is Pt. Wrap rather than build the complex serializer over Nullable<>.
        static IBsonSerializer WrapNullable(Type valueType, IBsonSerializer serializer)
            => Nullable.GetUnderlyingType(valueType) is { } underlying && underlying == serializer.ValueType
                ? CreateGenericSerializer(typeof(NullableSerializer<>), [underlying], serializer)
                : serializer;
    }

    /// <summary>
    /// Where <paramref name="complexProperty"/> is stored (its element name) and the serializer for its value.
    /// </summary>
    internal BsonSerializationInfo GetComplexPropertySerializationInfo(IReadOnlyComplexProperty complexProperty)
        => new(complexProperty.GetElementName(), GetComplexPropertySerializer(complexProperty), complexProperty.ClrType);

    /// <summary>
    /// Reads a native <c>DateTime.TimeOfDay</c> projection leaf, which the server computes as a whole number of
    /// milliseconds since midnight (<c>$dateDiff</c> in <c>millisecond</c> units), the representation the driver-LINQ
    /// translation also emits. The generic <see cref="TimeSpan"/> serializer would read that number as ticks.
    /// </summary>
    internal static readonly TimeSpanSerializer TimeOfDayMillisecondsSerializer = new(BsonType.Int64, TimeSpanUnits.Milliseconds);

    /// <summary>
    /// Reads a native <c>DateTimeOffset.TimeOfDay</c> projection leaf, which the server computes from the stored
    /// <c>Ticks</c> as a whole number of ticks since midnight.
    /// </summary>
    internal static readonly TimeSpanSerializer TimeOfDayTicksSerializer = new(BsonType.Int64, TimeSpanUnits.Ticks);

    /// <summary>
    /// <see cref="TimeOfDayMillisecondsSerializer"/> for a <paramref name="readType"/> of <see cref="TimeSpan"/> or
    /// <see cref="Nullable{TimeSpan}"/>.
    /// </summary>
    internal static IBsonSerializer CreateTimeOfDaySerializer(Type readType, bool ticks = false)
        => readType == typeof(TimeSpan) ? (ticks ? TimeOfDayTicksSerializer : TimeOfDayMillisecondsSerializer)
            : readType == typeof(TimeSpan?) ? new NullableSerializer<TimeSpan>(ticks ? TimeOfDayTicksSerializer : TimeOfDayMillisecondsSerializer)
            : throw new ArgumentException($"A TimeOfDay value can't be read as '{readType.ShortDisplayName()}'.", nameof(readType));

    internal static IBsonSerializer CreateTypeSerializer(Type type, IReadOnlyProperty? property = null)
        => type switch
        {
            _ when type == typeof(bool) => BooleanSerializer.Instance,
            _ when type == typeof(byte) => ByteSerializer.Instance,
            _ when type == typeof(char) => new CharSerializer(),
            _ when type == typeof(DateTime) => GetDateTimeSerializer(property),
            _ when type == typeof(DateTimeOffset) => new DateTimeOffsetSerializer(),
            _ when type == typeof(DateOnly) => DateOnlySerializer.Instance,
            _ when type == typeof(TimeOnly) => TimeOnlySerializer.Instance,
            _ when type == typeof(decimal) => new DecimalSerializer(),
            _ when type == typeof(double) => DoubleSerializer.Instance,
            _ when type == typeof(Guid) => GuidSerializer.StandardInstance,
            _ when type == typeof(short) => Int16Serializer.Instance,
            _ when type == typeof(int) => Int32Serializer.Instance,
            _ when type == typeof(long) => Int64Serializer.Instance,
            _ when type == typeof(ObjectId) => ObjectIdSerializer.Instance,
            _ when type == typeof(TimeSpan) => new TimeSpanSerializer(),
            _ when type == typeof(sbyte) => SByteSerializer.Instance,
            _ when type == typeof(float) => SingleSerializer.Instance,
            _ when type == typeof(string) => StringSerializer.Instance,
            _ when type == typeof(ushort) => UInt16Serializer.Instance,
            _ when type == typeof(uint) => new UInt32Serializer(),
            _ when type == typeof(ulong) => UInt64Serializer.Instance,
            _ when type == typeof(Decimal128) => Decimal128Serializer.Instance,
            _ when type == typeof(byte[]) => ByteArraySerializer.Instance,
            _ when type == typeof(BinaryVectorFloat32) => BinaryVectorFloat32Serializer,
            _ when type == typeof(BinaryVectorInt8) => BinaryVectorInt8Serializer,
            _ when type == typeof(BinaryVectorPackedBit) => BinaryVectorPackedBitSerializer,
            _ when type.IsEnum => EnumSerializer.Create(type),
            {IsArray: true}
                => GetArraySerializer(type, CreateTypeSerializer(type.GetElementType()!)),
            {IsGenericType: true} when type.GetGenericTypeDefinition() == typeof(Nullable<>)
                => GetNullableSerializer(type.GetGenericArguments()[0], property),
            {IsGenericType: true} when SupportsDictionary(type)
                => GetDictionarySerializer(type),
            {IsGenericType: true} when IsSupportedCollectionType(type)
                => GetCollectionSerializer(type, CreateTypeSerializer(type.GetGenericArguments()[0])),
            // ValueTuple/Tuple expose fields or get-only properties the driver's class map doesn't map, so a class map
            // would silently serialize an empty document. Tuple keys are handled by the callers (MongoTupleExpression).
            _ when typeof(ITuple).IsAssignableFrom(type)
                => throw new NotSupportedException($"No known serializer for tuple type '{type.ShortDisplayName()}'."),
            // Value-type and concrete-class POCOs (anonymous composite GroupBy keys, DTO keys, constructor projections).
            // Interfaces and abstract classes can't be auto-mapped, so they fall to the NotSupportedException below
            // rather than surfacing a driver class-map error. This factory has no model, so it can't tell an EF entity
            // type from a POCO: callers must route entity types through GetEntitySerializer, never here.
            {IsValueType: true, IsPrimitive: false} or {IsClass: true, IsAbstract: false}
                => CreateClassMapSerializer(type),
            _ => throw new NotSupportedException($"No known serializer for type '{type.ShortDisplayName()}'.")
        };

    /// <summary>
    /// Whether reading a sub-document whose elements are named after <paramref name="memberNames"/> as
    /// <paramref name="type"/> (through <see cref="CreateTypeSerializer(Type, IReadOnlyProperty?)"/>, as an alias read
    /// does) reads each member back from the element of its own name.
    /// </summary>
    /// <remarks>
    /// False when the type's class map names a member's element differently (by convention <c>Id</c> maps to
    /// <c>_id</c>; <c>[BsonElement]</c> renames), doesn't map it at all, or the type isn't read through a document
    /// serializer. A native projection that builds such a sub-document from member names must not be read back
    /// whole: the read throws <c>FormatException</c> ("Element 'Id' does not match any field or property") or loses
    /// the value.
    /// </remarks>
    internal static bool ReadsMembersFromElementsOfTheirOwnNames(Type type, IEnumerable<string> memberNames)
    {
        var readType = Nullable.GetUnderlyingType(type) ?? type;
        if (readType is not ({ IsValueType: true, IsPrimitive: false } or { IsClass: true, IsAbstract: false })
            || readType == typeof(string)
            || readType.IsArray
            || readType.IsEnum)
        {
            return false;
        }

        IBsonSerializer serializer;
        try
        {
            serializer = CreateTypeSerializer(readType);
        }
        catch (Exception e) when (e is BsonException or NotSupportedException or ArgumentException
                                       or InvalidOperationException or TargetInvocationException)
        {
            // The type can't be class-mapped: the whole-value read would fail the same way.
            return false;
        }

        if (serializer is not IBsonDocumentSerializer documentSerializer)
        {
            return false;
        }

        foreach (var memberName in memberNames)
        {
            if (!documentSerializer.TryGetMemberSerializationInfo(memberName, out var serializationInfo)
                || serializationInfo.ElementName != memberName)
            {
                return false;
            }
        }

        return true;
    }

    private static readonly ConcurrentDictionary<Type, IBsonSerializer> ClassMapSerializers = new();

    // The class maps this thread is building, so a member of a type that refers back to one of them is left alone (below).
    [ThreadStatic]
    private static HashSet<Type>? _classMapsUnderConstruction;

    // Adapted from BsonClassMapSerializationProvider in the C# driver. BsonClassMap.LookupClassMap would create and
    // freeze a map in the driver's global registry, making a later application RegisterClassMap<T> for the type throw.
    // So an application-registered map is honored, but otherwise an independent (unregistered) auto-map is built.
    private static IBsonSerializer CreateClassMapSerializer(Type type)
        => ClassMapSerializers.GetOrAdd(
            type, static t =>
            {
                BsonClassMap classMap;
                if (BsonClassMap.IsClassMapRegistered(t))
                {
                    classMap = BsonClassMap.LookupClassMap(t);
                }
                else
                {
                    classMap = (BsonClassMap)Activator.CreateInstance(typeof(BsonClassMap<>).MakeGenericType(t))!;
                    classMap.AutoMap();

                    var underConstruction = _classMapsUnderConstruction ??= [];
                    var added = underConstruction.Add(t);
                    try
                    {
                        UseOwnSerializersForClassMapMembers(classMap);
                    }
                    finally
                    {
                        if (added)
                        {
                            underConstruction.Remove(t);
                        }
                    }

                    classMap.Freeze();
                }

                return (IBsonSerializer)Activator.CreateInstance(typeof(BsonClassMapSerializer<>).MakeGenericType(t), classMap)!;
            });

    // AutoMap leaves every member to ask the driver's registry for its serializer when it is first used, and for a member
    // whose type is itself a POCO (or a collection of them) that answer is the driver's class-map fallback, which registers a
    // global class map for the type, as LookupClassMap would. So such a member gets the serializer this factory builds for its
    // type, as the type's own members do. A member the application configured (BsonSerializer attribute), a type with its own
    // serializer (attribute on the type, BsonValue, object), and a type that refers back to a class map still being built
    // (a recursive DTO) are left to the registry as before.
    private static void UseOwnSerializersForClassMapMembers(BsonClassMap classMap)
    {
        foreach (var memberMap in classMap.DeclaredMemberMaps)
        {
            if (memberMap.MemberInfo.IsDefined(typeof(BsonSerializerAttribute), inherit: true)
                || !TryGetClassMappedType(memberMap.MemberType, out _))
            {
                continue;
            }

            memberMap.SetSerializer(CreateTypeSerializer(memberMap.MemberType));
        }
    }

    // Whether the serializer CreateTypeSerializer builds for the type reads and writes a class-mapped POCO somewhere: the type
    // itself, or the item of an array, a collection, a dictionary or a nullable of it. classMapped is that POCO. False for a POCO
    // whose class map this thread is still building (a recursive type), which is not asked for its serializer: that would build it again.
    private static bool TryGetClassMappedType(Type type, out Type classMapped)
    {
        classMapped = type;
        var current = Nullable.GetUnderlyingType(type) ?? type;

        while (true)
        {
            if (current.IsArray)
            {
                current = current.GetElementType()!;
            }
            else if (current.IsGenericType && SupportsDictionary(current))
            {
                current = current.GetGenericArguments()[1];
            }
            else if (current.IsGenericType && IsSupportedCollectionType(current) && current.GetGenericArguments().Length == 1)
            {
                current = current.GetGenericArguments()[0];
            }
            else
            {
                break;
            }

            current = Nullable.GetUnderlyingType(current) ?? current;
        }

        if (current == typeof(object)
            || typeof(BsonValue).IsAssignableFrom(current)
            || current.IsDefined(typeof(BsonSerializerAttribute), inherit: true)
            || current.IsEnum
            || current.IsInterface
            || current.IsAbstract
            || typeof(ITuple).IsAssignableFrom(current)
            || _classMapsUnderConstruction?.Contains(current) == true)
        {
            return false;
        }

        try
        {
            if (CreateTypeSerializer(current) is { } serializer
                && serializer.GetType() is { IsGenericType: true } serializerType
                && serializerType.GetGenericTypeDefinition() == typeof(BsonClassMapSerializer<>))
            {
                classMapped = current;
                return true;
            }
        }
        catch (NotSupportedException)
        {
        }

        return false;
    }

    private static readonly Type[] TupleSerializerTypes =
    [
        typeof(TupleSerializer<>), typeof(TupleSerializer<,>), typeof(TupleSerializer<,,>), typeof(TupleSerializer<,,,>),
        typeof(TupleSerializer<,,,,>), typeof(TupleSerializer<,,,,,>), typeof(TupleSerializer<,,,,,,>),
        typeof(TupleSerializer<,,,,,,,>)
    ];

    private static readonly Type[] ValueTupleSerializerTypes =
    [
        typeof(ValueTupleSerializer<>), typeof(ValueTupleSerializer<,>), typeof(ValueTupleSerializer<,,>),
        typeof(ValueTupleSerializer<,,,>), typeof(ValueTupleSerializer<,,,,>), typeof(ValueTupleSerializer<,,,,,>),
        typeof(ValueTupleSerializer<,,,,,,>), typeof(ValueTupleSerializer<,,,,,,,>)
    ];

    /// <summary>
    /// The serializer for a <see cref="Tuple"/> or <see cref="ValueTuple"/> type, which writes one BSON array per tuple (what a
    /// <c>MongoTupleExpression</c> needle is compared with), each item through the serializer this factory builds for its type.
    /// <see cref="CreateTypeSerializer(Type, IReadOnlyProperty?)"/> refuses tuples: a class map would write an empty document.
    /// </summary>
    internal static IBsonSerializer CreateTupleSerializer(Type type)
    {
        var arguments = type.IsGenericType ? type.GetGenericArguments() : [];
        var definitions = type.IsGenericType && type.GetGenericTypeDefinition() is var definition
                          && (definition.FullName?.StartsWith("System.ValueTuple`", StringComparison.Ordinal) == true
                              || definition.FullName?.StartsWith("System.Tuple`", StringComparison.Ordinal) == true)
            ? type.IsValueType ? ValueTupleSerializerTypes : TupleSerializerTypes
            : null;

        if (definitions is null || arguments.Length is < 1 or > 8)
        {
            throw new NotSupportedException($"No known serializer for tuple type '{type.ShortDisplayName()}'.");
        }

        var itemSerializers = arguments
            .Select(argument => typeof(ITuple).IsAssignableFrom(argument)
                ? CreateTupleSerializer(argument)
                : CreateTypeSerializer(argument))
            .Cast<object>()
            .ToArray();

        return (IBsonSerializer)Activator.CreateInstance(definitions[arguments.Length - 1].MakeGenericType(arguments), itemSerializers)!;
    }

    internal static BsonType GetBsonType(Type type)
        => type switch
        {
            _ when type == typeof(bool) => BsonType.Boolean,
            _ when type == typeof(byte) => BsonType.Int32,
            _ when type == typeof(char) => BsonType.Int32,
            _ when type == typeof(DateTime) => BsonType.DateTime,
            _ when type == typeof(DateTimeOffset) => BsonType.Document,
            _ when type == typeof(DateOnly) => BsonType.DateTime,
            _ when type == typeof(TimeOnly) => BsonType.Int64,
            _ when type == typeof(decimal) => BsonType.Decimal128,
            _ when type == typeof(double) => BsonType.Double,
            _ when type == typeof(Guid) => BsonType.Binary,
            _ when type == typeof(short) => BsonType.Int32,
            _ when type == typeof(int) => BsonType.Int32,
            _ when type == typeof(long) => BsonType.Int64,
            _ when type == typeof(ObjectId) => BsonType.ObjectId,
            _ when type == typeof(TimeSpan) => BsonType.String,
            _ when type == typeof(sbyte) => BsonType.Int32,
            _ when type == typeof(float) => BsonType.Double,
            _ when type == typeof(string) => BsonType.String,
            _ when type == typeof(ushort) => BsonType.Int32,
            _ when type == typeof(uint) => BsonType.Int32,
            _ when type == typeof(ulong) => BsonType.Int64,
            _ when type == typeof(Decimal128) => BsonType.Decimal128,
            _ when type == typeof(byte[]) => BsonType.Binary,
            _ when type.IsEnum => Enum.GetUnderlyingType(type) == typeof(long) ? BsonType.Int64 : BsonType.Int32,
            {IsArray: true} => BsonType.Array,
            {IsGenericType: true} when type.GetGenericTypeDefinition() == typeof(Nullable<>)
                => GetBsonType(type.GetGenericArguments()[0]),
            {IsGenericType: true} when SupportsDictionary(type) => BsonType.Document,
            {IsGenericType: true} => BsonType.Array,
            _ => BsonType.Document
        };

    internal static IBsonSerializer CreateTypeSerializer(IReadOnlyProperty property)
    {
        if (property.FindTypeMapping() is {Converter: { } converter})
        {
            return CreateValueConverterSerializer(converter, property);
        }

        var serializer = CreateTypeSerializer(property.ClrType, property);

        return property.GetBsonRepresentation() is { } bsonRepresentation
            ? ApplyBsonRepresentation(bsonRepresentation, serializer)
            : serializer;
    }

    /// <summary>The serializer for a value that <paramref name="converter"/> has already converted to its provider type.</summary>
    internal static IBsonSerializer CreateProviderTypeSerializer(ValueConverter converter, IReadOnlyProperty property)
    {
        var serializer = CreateTypeSerializer(converter.ProviderClrType);

        return property.GetBsonRepresentation() is { } bsonRepresentation
            ? ApplyBsonRepresentation(bsonRepresentation, serializer)
            : serializer;
    }

    private static IBsonSerializer CreateValueConverterSerializer(ValueConverter converter, IReadOnlyProperty property)
    {
        if (converter.ModelClrType.IsNullableValueType())
        {
            throw new NotSupportedException(
                $"Unsupported ValueConverter for 'Nullable<{converter.ModelClrType.UnwrapNullableType().Name
                }>' encountered. Null conversion must be left to EF Core. "
                + $"If using HasConversion with conversion expressions directly move them to constructor arguments of a ValueConverter instead. "
                + $"For example: mb.Entity<{property.DeclaringType.DisplayName()}>().Property(e => e.{property.Name
                }).HasConversion(x => x, y => y) becomes .HasConversion(new ValueConverter(x => x, y => y));");
        }

        var typeSerializer = CreateProviderTypeSerializer(converter, property);

        var valueConverterSerializerType = typeof(ValueConverterSerializer<,>)
            .MakeGenericType(converter.ModelClrType, converter.ProviderClrType);

        return (IBsonSerializer?)Activator.CreateInstance(valueConverterSerializerType, converter, typeSerializer)
               ?? throw new InvalidOperationException($"Unable to create '{valueConverterSerializerType.ShortDisplayName()}'.");
    }

    private static IBsonSerializer ApplyBsonRepresentation(
        BsonRepresentationConfiguration representation,
        IBsonSerializer typeSerializer)
    {
        if (typeSerializer is INullableSerializer nullableSerializer)
        {
            var valueSerializer = ApplyBsonRepresentation(representation, nullableSerializer.ValueSerializer);
            return NullableSerializer.Create(valueSerializer);
        }

        if (typeSerializer is not IRepresentationConfigurable representationConfigurable)
        {
            return typeSerializer;
        }

        var representationTypeSerializer = representationConfigurable.WithRepresentation(representation.BsonType);
        if (representationTypeSerializer is not IRepresentationConverterConfigurable converterConfigurable)
        {
            return representationTypeSerializer;
        }

        var allowOverflow = representation.AllowOverflow ?? false;
        var allowTruncation = representation.AllowTruncation ?? representation.BsonType == BsonType.Decimal128;
        return converterConfigurable.WithConverter(new RepresentationConverter(allowOverflow, allowTruncation));
    }

    private static DateTimeSerializer GetDateTimeSerializer(IReadOnlyProperty? property)
        => property?.GetDateTimeKind() switch
        {
            DateTimeKind.Local => DateTimeSerializer.LocalInstance,
            DateTimeKind.Utc => DateTimeSerializer.UtcInstance,
            _ => DateTimeSerializer.Instance
        };

    private static IBsonSerializer GetNullableSerializer(Type elementType, IReadOnlyProperty? property)
        => CreateGenericSerializer(typeof(NullableSerializer<>), [elementType], CreateTypeSerializer(elementType, property));

    private static IBsonSerializer GetArraySerializer(Type type, IBsonSerializer childSerializer)
    {
        if (type.GetArrayRank() != 1)
        {
            throw new NotSupportedException($"Unsupported multi-dimensional array type '{type.ShortDisplayName()
            }'. Only single-dimension arrays are supported.");
        }

        return CreateGenericSerializer(typeof(ArraySerializer<>), [type.GetElementType()!], childSerializer);
    }

    internal IBsonSerializer GetNavigationSerializer(IReadOnlyNavigation navigation)
        => navigation.IsCollection
            ? GetCollectionSerializer(navigation.ClrType, GetEntitySerializer(navigation.TargetEntityType))
            : GetEntitySerializer(navigation.TargetEntityType);

    /// <summary>
    /// The serializer of a <see cref="List{T}"/> of <paramref name="entityType"/> entities, for an array a navigation-less
    /// <c>$lookup</c> produces (<see cref="GetNavigationSerializer"/> needs a navigation to derive the collection type from).
    /// </summary>
    internal IBsonSerializer GetEntityListSerializer(IEntityType entityType)
        => GetCollectionSerializer(typeof(List<>).MakeGenericType(entityType.ClrType), GetEntitySerializer(entityType));

    private static IBsonSerializer GetCollectionSerializer(Type type, IBsonSerializer childSerializer)
    {
        var memoryType = type.TryGetItemType(typeof(Memory<>));
        if (memoryType is not null)
        {
            return CreateGenericSerializer(typeof(MemorySerializer<>), [memoryType]);
        }

        var readOnlyMemoryType = type.TryGetItemType(typeof(ReadOnlyMemory<>));
        if (readOnlyMemoryType is not null)
        {
            return CreateGenericSerializer(typeof(ReadonlyMemorySerializer<>), [readOnlyMemoryType]);
        }

        var enumerableInterface = type.GetGenericTypeDefinition() == typeof(IEnumerable<>)
            ? type
            : type.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>));

        if (enumerableInterface == null)
        {
            throw new NotSupportedException($"Unsupported collection type '{type.ShortDisplayName()}'.");
        }

        var itemType = enumerableInterface.GetTypeInfo().GetGenericArguments()[0];

        var readOnlyCollectionType = typeof(ReadOnlyCollection<>).MakeGenericType(itemType);
        if (type == readOnlyCollectionType)
        {
            return CreateGenericSerializer(typeof(ReadOnlyCollectionSerializer<>), [itemType], childSerializer);
        }

        if (readOnlyCollectionType.GetTypeInfo().IsAssignableFrom(type))
        {
            return CreateGenericSerializer(typeof(ReadOnlyCollectionSubclassSerializer<,>), [type, itemType], childSerializer);
        }

        if (type.IsInterface)
        {
            var listType = typeof(List<>).MakeGenericType(itemType);
            if (type.IsAssignableFrom(listType))
            {
                return CreateGenericSerializer(typeof(IEnumerableDeserializingAsCollectionSerializer<,,>),
                    [type, itemType, listType], childSerializer);
            }
        }

        return CreateGenericSerializer(typeof(EnumerableInterfaceImplementerSerializer<,>), [type, itemType], childSerializer);
    }

    internal static BsonSerializationInfo GetPropertySerializationInfo(IReadOnlyProperty property)
    {
        var serializer = CreateTypeSerializer(property);

        if (property.IsPrimaryKey() && property.DeclaringType is IEntityType entityType
                                    && entityType.FindPrimaryKey()?.Properties.Count > 1)
        {
            return BsonSerializationInfo.CreateWithPath(
                ["_id", property.GetElementName()], serializer, serializer.ValueType);
        }

        var type = property.ClrType;
        var binaryVectorType = property.GetBinaryVectorDataType();
        if (binaryVectorType != null)
        {
            return new BsonSerializationInfo(
                property.GetElementName(),
                CreateBinaryVectorSerializer(type, binaryVectorType.Value),
                serializer.ValueType);
        }

        return new BsonSerializationInfo(property.GetElementName(), serializer, serializer.ValueType);
    }

    private static IBsonSerializer CreateBinaryVectorSerializer(Type type, BinaryVectorDataType binaryVectorDataType)
    {
        if (type.IsArray)
        {
            return CreateSerializerInstance(typeof(ArrayAsBinaryVectorSerializer<>).MakeGenericType(type.GetElementType()!), binaryVectorDataType);
        }

        var memoryType = type.TryGetItemType(typeof(Memory<>));
        if (memoryType is not null)
        {
            return CreateSerializerInstance(typeof(MemoryAsBinaryVectorSerializer<>).MakeGenericType(memoryType), binaryVectorDataType);
        }

        var readOnlyMemoryType = type.TryGetItemType(typeof(ReadOnlyMemory<>));
        if (readOnlyMemoryType is not null)
        {
            return CreateSerializerInstance(typeof(ReadOnlyMemoryAsBinaryVectorSerializer<>).MakeGenericType(readOnlyMemoryType), binaryVectorDataType);
        }

        throw new NotSupportedException($"Type '{type.ShortDisplayName()}' cannot be serialized as a binary vector.");

        static IBsonSerializer CreateSerializerInstance(Type serializerType, BinaryVectorDataType binaryVectorDataType)
            => (IBsonSerializer)Activator.CreateInstance(serializerType, binaryVectorDataType)!;
    }

    private static IBsonSerializer GetDictionarySerializer(Type type)
    {
        var genericTypeDefinition = type.GetGenericTypeDefinition();

        var dictionaryInterface = genericTypeDefinition == typeof(IDictionary<,>)
            ? type
            : type.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IDictionary<,>));

        if (dictionaryInterface != null)
        {
            var genericArguments = dictionaryInterface.GetTypeInfo().GetGenericArguments();
            var keyType = genericArguments[0];
            var valueType = genericArguments[1];
            var concreteType = type.IsInterface
                ? typeof(Dictionary<,>).MakeGenericType(keyType, valueType)
                : type;
            return CreateDictionarySerializer(
                typeof(DictionaryInterfaceImplementerSerializer<,,>), concreteType, keyType, valueType);
        }

        var readOnlyDictionaryInterface = genericTypeDefinition == typeof(IReadOnlyDictionary<,>)
            ? type
            : type.GetInterfaces()
                .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>));

        if (readOnlyDictionaryInterface != null)
        {
            var genericArguments = readOnlyDictionaryInterface.GetTypeInfo().GetGenericArguments();
            var keyType = genericArguments[0];
            var valueType = genericArguments[1];
            var concreteType = type.IsInterface
                ? typeof(ReadOnlyDictionary<,>).MakeGenericType(keyType, valueType)
                : type;
            return CreateDictionarySerializer(
                typeof(ReadOnlyDictionaryInterfaceImplementerSerializer<,,>), concreteType, keyType, valueType);
        }

        throw new NotSupportedException($"Unsupported dictionary type '{type.ShortDisplayName()}'.");
    }

    // The driver's dictionary serializers ask the registry for their key and value serializers unless given them, and for a value
    // that is a POCO that is the class-map fallback. So a dictionary with string keys and such values is given its serializers,
    // the value's from this factory, as a collection's item serializer is.
    private static IBsonSerializer CreateDictionarySerializer(Type serializer, Type concreteType, Type keyType, Type valueType)
        => keyType == typeof(string) && TryGetClassMappedType(valueType, out _)
            ? CreateGenericSerializer(
                serializer, [concreteType, keyType, valueType],
                DictionaryRepresentation.Document, StringSerializer.Instance, CreateTypeSerializer(valueType))
            : CreateGenericSerializer(serializer, [concreteType, keyType, valueType]);

    private static IBsonSerializer CreateGenericSerializer(Type serializer, Type[] genericArgs, params object[] constructorArgs)
        => (IBsonSerializer)Activator.CreateInstance(serializer.MakeGenericType(genericArgs), constructorArgs)!;
}
