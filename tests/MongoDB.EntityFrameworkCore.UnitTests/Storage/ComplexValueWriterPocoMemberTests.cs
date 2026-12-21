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

#if !EF8

using Microsoft.EntityFrameworkCore;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.EntityFrameworkCore.Storage;

namespace MongoDB.EntityFrameworkCore.UnitTests.Storage;

/// <summary>
/// A complex value is written member by member through the factory's serializers (<c>ComplexValueWriter.WriteSubdocument</c>).
/// A member whose CLR type is a POCO with a POCO of its own (the specification suite's <c>License.Tag</c>) is written by a
/// class-map serializer whose member must not come from the driver's class-map fallback.
/// </summary>
public class ComplexValueWriterPocoMemberTests
{
    private class WriterTag { public string Text { get; set; } = ""; }

    private struct WriterLicense
    {
        public WriterTag Tag { get; set; }
        public int Number { get; set; }
    }

    private class WriterHome
    {
        public string City { get; set; } = "";
        public WriterLicense License { get; set; }
    }

    private class WriterHolder
    {
        public int Id { get; set; }
        public WriterHome Home { get; set; } = new();
    }

    [Fact]
    public void A_poco_member_with_a_poco_of_its_own_is_written_without_the_drivers_class_map_fallback()
    {
        using var db = SingleEntityDbContext.Create<WriterHolder>(mb =>
        {
            mb.Entity<WriterHolder>().ComplexProperty(h => h.Home, home => home.Property(h => h.License));
        });
        var complexProperty = db.Model.FindEntityType(typeof(WriterHolder))!.FindComplexProperty(nameof(WriterHolder.Home))!;

        var written = ComplexValueWriter.SerializeDetachedComplexValue(
            complexProperty,
            new WriterHome { City = "c", License = new WriterLicense { Tag = new WriterTag { Text = "t" }, Number = 9 } });

        Assert.Equal("""{ "City" : "c", "License" : { "Tag" : { "Text" : "t" }, "Number" : 9 } }""", written.ToString());
        Assert.False(BsonClassMap.IsClassMapRegistered(typeof(WriterTag)));
        Assert.False(BsonClassMap.IsClassMapRegistered(typeof(WriterLicense)));
    }
}

#endif
