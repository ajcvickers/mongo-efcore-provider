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

using System.Collections;
using MongoDB.Bson;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;

/// <summary>
/// The BSON a test says it stores for a CLR value, written out in one place instead of left to the driver's class maps.
/// </summary>
/// <remarks>
/// These are the shapes the driver's typed collections wrote by default, which the provider's mapping is expected to read and
/// write too: small integers as <c>Int32</c>, <c>ulong</c> as <c>Int64</c>, <c>float</c> as <c>Double</c>, <c>decimal</c> as
/// <c>Decimal128</c>, <c>char</c> as its <c>Int32</c> code, <c>Guid</c> as standard binary, <c>DateOnly</c> as a UTC <c>DateTime</c>,
/// <c>TimeOnly</c> as ticks, <c>TimeSpan</c> as its <c>"c"</c> string, an enum as its <c>Int32</c> value, a collection as an array and
/// a string-keyed dictionary as a document. A test that is about a different shape writes the <see cref="BsonValue"/> out itself.
/// </remarks>
public static class BsonShape
{
    public static BsonValue Of(object? value)
        => value switch
        {
            null => BsonNull.Value,
            BsonValue bson => bson,
            string s => new BsonString(s),
            bool b => b,
            byte or sbyte or short or ushort or int => Convert.ToInt32(value),
            uint u => checked((int)u),
            long l => l,
            ulong ul => checked((long)ul),
            float f => (double)f,
            double d => d,
            decimal m => new BsonDecimal128(m),
            Decimal128 d128 => new BsonDecimal128(d128),
            char c => (int)c,
            ObjectId id => id,
            Guid g => new BsonBinaryData(g, GuidRepresentation.Standard),
            DateTime dt => new BsonDateTime(dt.ToUniversalTime()),
            DateOnly d => new BsonDateTime(DateTime.SpecifyKind(d.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc)),
            TimeOnly t => t.Ticks,
            TimeSpan ts => ts.ToString("c"),
            byte[] bytes => new BsonBinaryData(bytes),
            Enum e => Convert.ToInt32(e),
            IDictionary dictionary => OfDictionary(dictionary),
            IEnumerable items => new BsonArray(items.Cast<object?>().Select(Of)),
            _ => throw new NotSupportedException($"BsonShape has no shape for {value.GetType()}; write the BsonValue out.")
        };

    private static BsonDocument OfDictionary(IDictionary dictionary)
    {
        var document = new BsonDocument();
        foreach (DictionaryEntry entry in dictionary)
        {
            document.Add((string)entry.Key, Of(entry.Value));
        }

        return document;
    }
}
