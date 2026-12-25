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

using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.UnitTests.Query.NativeTranslation;

/// <summary>
/// <see cref="MongoPipelineFactory.MayReadField"/>: a bulk operation's filter must not read a field that only a dropped stage fills.
/// </summary>
public class MongoPipelineFactoryMayReadFieldTests
{
    private static bool Reads(MongoPipelineFactory.StageSlot slot)
        => new MongoPipelineFactory([slot], new PlaceholderTable()).MayReadField("_lookup_Orders");

    [Theory]
    [InlineData("{ $match: { _lookup_Orders: { $size: 0 } } }")]
    [InlineData("{ $match: { '_lookup_Orders.0': { $exists: false } } }")]
    [InlineData("{ $match: { $or: [{ Name: 'a' }, { _lookup_Orders: { $elemMatch: { Quantity: 1 } } }] } }")]
    [InlineData("{ $match: { $expr: { $eq: [{ $size: '$_lookup_Orders' }, '$Rank'] } } }")]
    [InlineData("{ $match: { $expr: { $eq: [{ $sum: '$_lookup_Orders.Quantity' }, 0] } } }")]
    [InlineData("{ $match: { $expr: { $eq: [{ $size: '$$ROOT._lookup_Orders' }, 0] } } }")]
    [InlineData("{ $match: { $expr: { $eq: [{ $size: { $getField: '_lookup_Orders' } }, 0] } } }")]
    public void A_field_that_is_mentioned_is_read(string stage)
        => Assert.True(Reads(MongoPipelineFactory.StageSlot.Rendered(BsonDocument.Parse(stage))));

    [Theory]
    [InlineData("{ $match: { Name: 'a', Orders: { $size: 0 } } }")]
    [InlineData("{ $match: { _lookup_OrdersArchive: { $size: 0 } } }")]
    [InlineData("{ $match: { $expr: { $eq: [{ $strLenCP: '$Name' }, { $size: '$_lookup_OrdersArchive' }] } } }")]
    public void A_field_that_is_not_mentioned_is_not_read(string stage)
        => Assert.False(Reads(MongoPipelineFactory.StageSlot.Rendered(BsonDocument.Parse(stage))));

    [Fact]
    public void A_deferred_stage_may_read_any_field()
        => Assert.True(Reads(MongoPipelineFactory.StageSlot.Deferred(_ => new BsonDocument("$match", new BsonDocument()))));
}
