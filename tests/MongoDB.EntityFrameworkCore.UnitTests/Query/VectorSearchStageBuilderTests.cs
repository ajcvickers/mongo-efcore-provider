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
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Metadata;
using MongoDB.EntityFrameworkCore.Query;
using MongoDB.EntityFrameworkCore.Query.Visitors;
using MongoDB.EntityFrameworkCore.Serializers;

namespace MongoDB.EntityFrameworkCore.UnitTests.Query;

/// <summary>
/// The native path builds the <c>$vectorSearch</c> stage as a plain <see cref="BsonDocument"/>
/// (<see cref="VectorSearchStageBuilder.BuildStage"/>) where it used to ask the driver's
/// <c>PipelineStageDefinitionBuilder.VectorSearch</c> to render one. The expected documents below are what that builder
/// produced (captured with the driver 3.14.1 and kept as literals, so they hold with no driver builder in the provider),
/// and each case is also compared with the driver rendering the same stage now, which catches a driver that changes it.
/// </summary>
public class VectorSearchStageBuilderTests
{
    private class Inner
    {
        public float[] Vec { get; set; } = [];
    }

    private class Book
    {
        public ObjectId Id { get; set; }

        [BsonElement("renamed")]
        public float[] Floats { get; set; } = [];

        public double[] Doubles { get; set; } = [];

        public Inner Inner { get; set; } = new();
    }

    private static SingleEntityDbContext<Book> CreateContext()
        => SingleEntityDbContext.Create<Book>(mb => mb.Entity<Book>(b =>
        {
            b.HasIndex(x => x.Floats, "FloatsIndex").IsVectorIndex(VectorSimilarity.Cosine, 2);
            b.HasIndex(x => x.Doubles, "DoublesIndex").IsVectorIndex(VectorSimilarity.Cosine, 2);
#if !EF8
            // A named index on an owned type needs EF9.
            b.OwnsOne(x => x.Inner, o =>
            {
                o.HasElementName("in");
                o.Property(x => x.Vec).HasElementName("v");
                o.HasIndex(x => x.Vec, "InnerIndex").IsVectorIndex(VectorSimilarity.Cosine, 2);
            });
#else
            b.Ignore(x => x.Inner);
#endif
        }));

    private static readonly Expression<Func<Book, float[]>> Floats = b => b.Floats;
    private static readonly Expression<Func<Book, double[]>> Doubles = b => b.Doubles;
    private static readonly Expression<Func<Book, float[]>> InnerVec = b => b.Inner.Vec;

    private static readonly QueryVector FloatVector = new[] { 0.33f, -0.52f };
    private static readonly QueryVector DoubleVector = new[] { 0.33, -0.52 };

    private const string FloatArray = "[0.33000001311302185, -0.51999998092651367]";
    private const string DoubleArray = "[0.33000000000000002, -0.52000000000000002]";

    private static readonly BsonDocument PreFilter = BsonDocument.Parse("{ a : 1 }");

    public static TheoryData<string, string, int, VectorQueryOptions, bool, string, string> Cases => new()
    {
        { "floats", nameof(Floats), 4, new("FloatsIndex"), false, nameof(FloatVector),
            $$"""{ "$vectorSearch" : { "path" : "renamed", "limit" : 4, "numCandidates" : 40, "index" : "FloatsIndex", "queryVector" : {{FloatArray}} } }""" },
        { "doubles", nameof(Doubles), 4, new("DoublesIndex"), false, nameof(DoubleVector),
            $$"""{ "$vectorSearch" : { "path" : "Doubles", "limit" : 4, "numCandidates" : 40, "index" : "DoublesIndex", "queryVector" : {{DoubleArray}} } }""" },
        { "double query vector on a float property", nameof(Floats), 4, new("FloatsIndex"), false, nameof(DoubleVector),
            $$"""{ "$vectorSearch" : { "path" : "renamed", "limit" : 4, "numCandidates" : 40, "index" : "FloatsIndex", "queryVector" : {{DoubleArray}} } }""" },
        { "pre-filter", nameof(Floats), 4, new("FloatsIndex"), true, nameof(FloatVector),
            $$"""{ "$vectorSearch" : { "path" : "renamed", "limit" : 4, "numCandidates" : 40, "index" : "FloatsIndex", "filter" : { "a" : 1 }, "queryVector" : {{FloatArray}} } }""" },
        { "exact has no numCandidates", nameof(Floats), 4, new("FloatsIndex", Exact: true), false, nameof(FloatVector),
            $$"""{ "$vectorSearch" : { "path" : "renamed", "limit" : 4, "index" : "FloatsIndex", "exact" : true, "queryVector" : {{FloatArray}} } }""" },
        { "exact with a pre-filter puts filter before exact", nameof(Floats), 4, new("FloatsIndex", Exact: true), true, nameof(FloatVector),
            $$"""{ "$vectorSearch" : { "path" : "renamed", "limit" : 4, "index" : "FloatsIndex", "filter" : { "a" : 1 }, "exact" : true, "queryVector" : {{FloatArray}} } }""" },
        { "explicit numCandidates", nameof(Floats), 4, new("FloatsIndex", NumberOfCandidates: 50), false, nameof(FloatVector),
            $$"""{ "$vectorSearch" : { "path" : "renamed", "limit" : 4, "numCandidates" : 50, "index" : "FloatsIndex", "queryVector" : {{FloatArray}} } }""" },
        { "numCandidates below the limit is passed through", nameof(Floats), 4, new("FloatsIndex", NumberOfCandidates: 3), false, nameof(FloatVector),
            $$"""{ "$vectorSearch" : { "path" : "renamed", "limit" : 4, "numCandidates" : 3, "index" : "FloatsIndex", "queryVector" : {{FloatArray}} } }""" },
        { "numCandidates above 10000 is passed through", nameof(Floats), 4, new("FloatsIndex", NumberOfCandidates: 20000), false, nameof(FloatVector),
            $$"""{ "$vectorSearch" : { "path" : "renamed", "limit" : 4, "numCandidates" : 20000, "index" : "FloatsIndex", "queryVector" : {{FloatArray}} } }""" },
        { "limit 1", nameof(Floats), 1, new("FloatsIndex"), false, nameof(FloatVector),
            $$"""{ "$vectorSearch" : { "path" : "renamed", "limit" : 1, "numCandidates" : 10, "index" : "FloatsIndex", "queryVector" : {{FloatArray}} } }""" },
        { "limit 1001 is not capped", nameof(Floats), 1001, new("FloatsIndex"), false, nameof(FloatVector),
            $$"""{ "$vectorSearch" : { "path" : "renamed", "limit" : 1001, "numCandidates" : 10010, "index" : "FloatsIndex", "queryVector" : {{FloatArray}} } }""" },
        { "limit int.MaxValue overflows numCandidates as the driver does", nameof(Floats), int.MaxValue, new("FloatsIndex"), false, nameof(FloatVector),
            $$"""{ "$vectorSearch" : { "path" : "renamed", "limit" : 2147483647, "numCandidates" : -10, "index" : "FloatsIndex", "queryVector" : {{FloatArray}} } }""" },
        { "int query vector", nameof(Floats), 4, new("FloatsIndex"), false, "IntVector",
            """{ "$vectorSearch" : { "path" : "renamed", "limit" : 4, "numCandidates" : 40, "index" : "FloatsIndex", "queryVector" : [1.0, 2.0] } }""" },
        { "text query", nameof(Floats), 4, new("FloatsIndex"), false, "TextQuery",
            """{ "$vectorSearch" : { "path" : "renamed", "limit" : 4, "numCandidates" : 40, "index" : "FloatsIndex", "query" : { "text" : "hello world" } } }""" },
        { "binary float32 vector", nameof(Floats), 4, new("FloatsIndex"), false, "BinaryFloat32",
            """{ "$vectorSearch" : { "path" : "renamed", "limit" : 4, "numCandidates" : 40, "index" : "FloatsIndex", "queryVector" : { "$binary" : { "base64" : "JwAAAIA/AAAAQA==", "subType" : "09" } } } }""" },
        { "binary int8 vector", nameof(Floats), 4, new("FloatsIndex"), false, "BinaryInt8",
            """{ "$vectorSearch" : { "path" : "renamed", "limit" : 4, "numCandidates" : 40, "index" : "FloatsIndex", "queryVector" : { "$binary" : { "base64" : "AwABAg==", "subType" : "09" } } } }""" },
        { "binary packed-bit vector", nameof(Floats), 4, new("FloatsIndex"), false, "BinaryPackedBit",
            """{ "$vectorSearch" : { "path" : "renamed", "limit" : 4, "numCandidates" : 40, "index" : "FloatsIndex", "queryVector" : { "$binary" : { "base64" : "EAABAg==", "subType" : "09" } } } }""" },
#if !EF8
        { "vector in an owned type is a dotted stored path", nameof(InnerVec), 4, new("InnerIndex"), false, nameof(FloatVector),
            $$"""{ "$vectorSearch" : { "path" : "in.v", "limit" : 4, "numCandidates" : 40, "index" : "InnerIndex", "queryVector" : {{FloatArray}} } }""" },
#endif
    };

    private static QueryVector GetQueryVector(string name)
        => name switch
        {
            nameof(FloatVector) => FloatVector,
            nameof(DoubleVector) => DoubleVector,
            "IntVector" => new[] { 1, 2 },
            "TextQuery" => "hello world",
            "BinaryFloat32" => new BinaryVectorFloat32(new[] { 1f, 2f }),
            "BinaryInt8" => new BinaryVectorInt8(new sbyte[] { 1, 2 }),
            "BinaryPackedBit" => new BinaryVectorPackedBit(new byte[] { 1, 2 }, 0),
            _ => throw new ArgumentOutOfRangeException(nameof(name))
        };

    private static LambdaExpression GetLambda(string name)
        => name switch
        {
            nameof(Floats) => Floats,
            nameof(Doubles) => Doubles,
            nameof(InnerVec) => InnerVec,
            _ => throw new ArgumentOutOfRangeException(nameof(name))
        };

    [Theory]
    [MemberData(nameof(Cases))]
    public void BuildStage_equals_the_captured_driver_document(
        string label, string lambdaName, int limit, VectorQueryOptions options, bool withPreFilter, string vectorName, string expected)
    {
        _ = label;
        using var db = CreateContext();
        var entityType = db.Model.FindEntityType(typeof(Book))!;

        var path = VectorSearchStageBuilder.ResolvePath(entityType, GetLambda(lambdaName));
        var stage = VectorSearchStageBuilder.BuildStage(
            path, options, withPreFilter ? PreFilter.DeepClone().AsBsonDocument : null, GetQueryVector(vectorName), limit);

        Assert.Equal(expected, stage.ToString());
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void BuildStage_equals_what_the_driver_builder_renders_now(
        string label, string lambdaName, int limit, VectorQueryOptions options, bool withPreFilter, string vectorName, string expected)
    {
        _ = label;
        _ = expected;
        using var db = CreateContext();
        var entityType = db.Model.FindEntityType(typeof(Book))!;
        var lambda = GetLambda(lambdaName);
        var queryVector = GetQueryVector(vectorName);

        var path = VectorSearchStageBuilder.ResolvePath(entityType, lambda);
        var ours = VectorSearchStageBuilder.BuildStage(
            path, options, withPreFilter ? PreFilter.DeepClone().AsBsonDocument : null, queryVector, limit);

        var resolved = VectorSearchStageBuilder.Resolve(entityType, typeof(Book), lambda, options, null!);
        object? filterDefinition = withPreFilter
            ? new BsonDocumentFilterDefinition<Book>(PreFilter.DeepClone().AsBsonDocument)
            : null;
        var driverStage = (PipelineStageDefinition<Book, Book>)MongoEFToLinqTranslatingExpressionVisitor.CreateDriverVectorSearchStage(
            entityType, lambda, resolved.Member, resolved.Options, filterDefinition, queryVector, limit);
        var serializer = (IBsonSerializer<Book>)new BsonSerializerFactory().GetEntitySerializer(entityType);
        var driver = driverStage.Render(new RenderArgs<Book>(serializer, BsonSerializer.SerializerRegistry)).Document;

        Assert.Equal(driver.ToString(), ours.ToString());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_non_positive_limit_is_the_shipped_wrapped_ArgumentOutOfRangeException(int limit)
    {
        var outer = Assert.Throws<TargetInvocationException>(
            () => VectorSearchStageBuilder.BuildStage("renamed", new("FloatsIndex"), null, FloatVector, limit));

        var inner = Assert.IsType<ArgumentOutOfRangeException>(outer.InnerException);
        Assert.Equal("limit", inner.ParamName);
    }

    [Fact]
    public void A_limit_the_driver_rejects_throws_the_same_exception_as_the_driver_builder()
    {
        using var db = CreateContext();
        var entityType = db.Model.FindEntityType(typeof(Book))!;
        var resolved = VectorSearchStageBuilder.Resolve(entityType, typeof(Book), Floats, new VectorQueryOptions("FloatsIndex"), null!);

        var driver = Assert.Throws<TargetInvocationException>(
            () => MongoEFToLinqTranslatingExpressionVisitor.CreateDriverVectorSearchStage(
                entityType, Floats, resolved.Member, resolved.Options, null, FloatVector, 0));
        var ours = Assert.Throws<TargetInvocationException>(
            () => VectorSearchStageBuilder.BuildStage("renamed", resolved.Options, null, FloatVector, 0));

        Assert.Equal(driver.InnerException!.GetType(), ours.InnerException!.GetType());
        Assert.Equal(driver.InnerException.Message, ours.InnerException.Message);
    }

#if !EF8
    [Fact]
    public void ResolvePath_refuses_a_member_that_is_not_a_stored_scalar()
    {
        using var db = CreateContext();
        var entityType = db.Model.FindEntityType(typeof(Book))!;
        Expression<Func<Book, Inner>> navigation = b => b.Inner;

        Assert.Throws<InvalidOperationException>(() => VectorSearchStageBuilder.ResolvePath(entityType, navigation));
    }
#endif
}
