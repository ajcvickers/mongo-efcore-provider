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

using System.Reflection;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.TestUtilities;
using MongoDB.Whippet.Linq;
#if !EF11
using Xunit.Abstractions;
#endif

namespace MongoDB.EntityFrameworkCore.SpecificationTests.Query;

public class NorthwindDbFunctionsQueryMongoTest
    : NorthwindDbFunctionsQueryTestBase<NorthwindQueryMongoFixture<NoopModelCustomizer>>
{
    public NorthwindDbFunctionsQueryMongoTest(
        NorthwindQueryMongoFixture<NoopModelCustomizer> fixture,
        ITestOutputHelper testOutputHelper)
        : base(fixture)
    {
        Fixture.TestMqlLoggerFactory.Clear();
    }

    [ConditionalFact]
    public virtual void Check_all_tests_overridden()
        => TestHelpers.AssertAllMethodsOverridden(GetType());

    public override async Task Like_literal(bool async)
    {
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: translation of Like issue EF-222
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Like_literal(async));
            return;
        }

        await base.Like_literal(async);

        AssertMql(
            """
Customers.{ "$match" : { "ContactName" : { "$regularExpression" : { "pattern" : "^.*M.*\\z", "options" : "is" } } } }, { "$count" : "v" }
""");
    }

    public override async Task Like_identity(bool async)
    {
        // Fails: translation of Like issue EF-222
        await AssertTranslationFailed(() =>
            base.Like_identity(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
    """
Customers.
""");
        }
    }

    public override async Task Like_literal_with_escape(bool async)
    {
        // Fails: translation of Like issue EF-222
        await AssertTranslationFailed(() =>
            base.Like_literal_with_escape(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
    """
Customers.
""");
        }
    }

    public override async Task Like_all_literals(bool async)
    {
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: translation of Like issue EF-222
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Like_all_literals(async), typeof(System.Reflection.TargetInvocationException));
            return;
        }

        await base.Like_all_literals(async);

        AssertMql(
            """
Customers.{ "$match" : { } }, { "$count" : "v" }
""");
    }

    public override async Task Like_all_literals_with_escape(bool async)
    {
        // Fails: translation of Like issue EF-222
        await MongoSpecTestHelpers.AssertNativeTranslationFailedAsync(
            () => base.Like_all_literals_with_escape(async), typeof(TargetInvocationException));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
    """
Customers.
""");
        }
    }


    private void AssertMql(params string[] expected)
        => Fixture.TestMqlLoggerFactory.AssertBaseline(expected);

    protected new static Task AssertTranslationFailed(Func<Task> query)
        => MongoSpecTestHelpers.AssertNativeTranslationFailedAsync(query);
}
