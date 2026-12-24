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

#if !EF8 && !EF9

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.Translations;
using Microsoft.EntityFrameworkCore.TestUtilities;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;

namespace MongoDB.EntityFrameworkCore.SpecificationTests.Query.Translations;

public class EnumTranslationsMongoTest : EnumTranslationsTestBase<MongoPinnedBasicTypesQueryFixture>
{
    public EnumTranslationsMongoTest(MongoPinnedBasicTypesQueryFixture fixture)
        : base(fixture)
        => Fixture.TestMqlLoggerFactory.Clear();

    [ConditionalFact]
    public virtual void Check_all_tests_overridden()
        => TestHelpers.AssertAllMethodsOverridden(GetType());

    // <generated>
    public override async Task Bitwise_and_enum_constant()
    {
        await base.Bitwise_and_enum_constant();

        AssertMql(
    """
    BasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$bitAnd" : ["$FlagsEnum", 1] }, 0] } } }
    """,
                //
                """
    BasicTypesEntities.{ "$match" : { "FlagsEnum" : { "$bitsAllSet" : 1 } } }
    """);
    }

    public override async Task Bitwise_and_integral_constant()
    {
        await base.Bitwise_and_integral_constant();

        AssertMql(
            """
BasicTypesEntities.{ "$match" : { "FlagsEnum" : { "$bitsAllSet" : 8 } } }
""",
            //
            """
BasicTypesEntities.{ "$match" : { "FlagsEnum" : { "$bitsAllSet" : 8 } } }
""",
            //
            """
BasicTypesEntities.{ "$match" : { "FlagsEnum" : { "$bitsAllSet" : 8 } } }
""");
    }

    public override async Task Bitwise_and_nullable_enum_with_constant()
    {
        await base.Bitwise_and_nullable_enum_with_constant();

        AssertMql(
    """
    NullableBasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$bitAnd" : ["$FlagsEnum", 8] }, 0] } } }
    """);
    }

    public override async Task Bitwise_or()
    {
        await base.Bitwise_or();

        AssertMql(
    """
    BasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$bitOr" : ["$FlagsEnum", 8] }, 0] } } }
    """);
    }

    public override async Task Bitwise_projects_values_in_select()
    {
        await base.Bitwise_projects_values_in_select();

        AssertMql(
    """
BasicTypesEntities.{ "$match" : { "FlagsEnum" : { "$bitsAllSet" : 8 } } }, { "$limit" : 1 }, { "$project" : { "BitwiseTrue" : { "$eq" : [{ "$bitAnd" : ["$FlagsEnum", 8] }, 8] }, "BitwiseFalse" : { "$eq" : [{ "$bitAnd" : ["$FlagsEnum", 8] }, 4] }, "BitwiseValue" : { "$bitAnd" : ["$FlagsEnum", 8] }, "_id" : 0 } }
""");
    }

    public override async Task Equality_nullable_enum_to_constant()
    {
        await base.Equality_nullable_enum_to_constant();

        AssertMql(
    """
NullableBasicTypesEntities.{ "$match" : { "Enum" : { "$eq" : 0 } } }
""");
    }

    public override async Task Equality_nullable_enum_to_null_constant()
    {
        await base.Equality_nullable_enum_to_null_constant();

        AssertMql(
    """
NullableBasicTypesEntities.{ "$match" : { "Enum" : { "$eq" : null } } }
""");
    }

    public override async Task Equality_nullable_enum_to_null_parameter()
    {
        await base.Equality_nullable_enum_to_null_parameter();

        AssertMql(
    """
NullableBasicTypesEntities.{ "$match" : { "Enum" : { "$eq" : null } } }
""");
    }

    public override async Task Equality_nullable_enum_to_nullable_parameter()
    {
        await base.Equality_nullable_enum_to_nullable_parameter();

        AssertMql(
    """
NullableBasicTypesEntities.{ "$match" : { "Enum" : { "$eq" : 0 } } }
""");
    }

    public override async Task Equality_nullable_enum_to_parameter()
    {
        await base.Equality_nullable_enum_to_parameter();

        AssertMql(
    """
NullableBasicTypesEntities.{ "$match" : { "Enum" : { "$eq" : 0 } } }
""");
    }

    public override async Task Equality_to_constant()
    {
        await base.Equality_to_constant();

        AssertMql(
    """
BasicTypesEntities.{ "$match" : { "Enum" : { "$eq" : 0 } } }
""");
    }

    public override async Task Equality_to_parameter()
    {
        await base.Equality_to_parameter();

        AssertMql(
    """
BasicTypesEntities.{ "$match" : { "Enum" : { "$eq" : 0 } } }
""");
    }

    public override async Task HasFlag()
    {
        if (!TestServer.SupportsBitwiseOperators)
        {
            return;
        }

        await base.HasFlag();

        AssertMql(
            """
BasicTypesEntities.{ "$match" : { "FlagsEnum" : { "$bitsAllSet" : 8 } } }
""",
            //
            """
BasicTypesEntities.{ "$match" : { "FlagsEnum" : { "$bitsAllSet" : 12 } } }
""",
            //
            """
BasicTypesEntities.{ "$match" : { "FlagsEnum" : { "$bitsAllSet" : 8 } } }
""",
            //
            """
BasicTypesEntities.{ "$match" : { "FlagsEnum" : { "$bitsAllSet" : 8 } } }
""",
            //
            """
BasicTypesEntities.{ "$match" : { "$expr" : { "$eq" : [{ "$bitAnd" : [8, "$FlagsEnum"] }, "$FlagsEnum"] } } }
""",
            //
            """
BasicTypesEntities.{ "$match" : { "FlagsEnum" : { "$bitsAllSet" : 8 } } }, { "$limit" : 1 }, { "$project" : { "hasFlagTrue" : { "$eq" : [{ "$bitAnd" : ["$FlagsEnum", 8] }, 8] }, "hasFlagFalse" : { "$eq" : [{ "$bitAnd" : ["$FlagsEnum", 4] }, 4] }, "_id" : 0 } }
""");
    }

    public override async Task HasFlag_with_non_nullable_parameter()
    {
        await base.HasFlag_with_non_nullable_parameter();

        AssertMql(
    """
    BasicTypesEntities.{ "$match" : { "FlagsEnum" : { "$bitsAllSet" : 8 } } }
    """);
    }

    public override async Task HasFlag_with_nullable_parameter()
    {
        await base.HasFlag_with_nullable_parameter();

        AssertMql(
    """
BasicTypesEntities.{ "$match" : { "FlagsEnum" : { "$bitsAllSet" : 8 } } }
""");
    }

    public override async Task Where_bitwise_and_nullable_enum_with_non_nullable_parameter()
    {
        await base.Where_bitwise_and_nullable_enum_with_non_nullable_parameter();

        AssertMql(
    """
    NullableBasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$bitAnd" : ["$FlagsEnum", 8] }, 0] } } }
    """);
    }

    public override async Task Where_bitwise_and_nullable_enum_with_null_constant()
    {
        await base.Where_bitwise_and_nullable_enum_with_null_constant();

        AssertMql(
    """
    NullableBasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$bitAnd" : ["$FlagsEnum", null] }, 0] } } }
    """);
    }

    public override async Task Where_bitwise_and_nullable_enum_with_nullable_parameter()
    {
        await base.Where_bitwise_and_nullable_enum_with_nullable_parameter();

        AssertMql(
    """
    NullableBasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$bitAnd" : ["$FlagsEnum", 8] }, 0] } } }
    """,
                //
                """
    NullableBasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$bitAnd" : ["$FlagsEnum", null] }, 0] } } }
    """);
    }
    // </generated>

    private TestServer TestServer
        => ((MongoTestStore)Fixture.TestStore).TestServer;

    private void AssertMql(params string[] expected)
        => Fixture.TestMqlLoggerFactory.AssertBaseline(expected);
}

#endif
