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


using System.ComponentModel.DataAnnotations;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Metadata;
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Query.Expressions;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation.Stages;

namespace MongoDB.EntityFrameworkCore.UnitTests.Query.NativeTranslation;

/// <summary>
/// Predicates that have an exact query-operator form and so must not render as <c>$expr</c>, which cannot use an index on the
/// field: string <c>Compare</c>/<c>CompareTo</c>, modulo against a constant, and a double-negated bool (#195).
/// </summary>
public class MongoIndexablePredicateRenderingTests
{
    private class Widget
    {
        public int Id { get; set; }

        [Required]
        public string Text { get; set; } = "";

        public string? Maybe { get; set; }
        public string? Other { get; set; }
        public int Number { get; set; }
        public int? MaybeNumber { get; set; }
        public long Big { get; set; }
        public double Real { get; set; }
        public bool Flag { get; set; }
        public bool? MaybeFlag { get; set; }
    }

    private static IEntityType WidgetType()
    {
        using var db = SingleEntityDbContext.Create<Widget>();
        return db.Model.FindEntityType(typeof(Widget))!;
    }

    private static MongoExpression Translate(Expression<Func<Widget, bool>> predicate)
    {
        Assert.True(new MongoExpressionTranslator(WidgetType()).TryTranslate(predicate.Body, out var result));
        return result!;
    }

    private static BsonDocument Render(MongoExpression node)
        => Assert.IsType<BsonDocument>(new MongoQueryLanguageRenderer().Render(node, new PlaceholderTable()));

    private static void AssertIndexable(string expected, Expression<Func<Widget, bool>> predicate)
    {
        var node = Translate(predicate);
        Assert.Equal(BsonDocument.Parse(expected), Render(node));
        Assert.True(MongoQueryLanguageRenderer.IsQueryDialectRenderable(node));
    }

    private static void AssertExpr(Expression<Func<Widget, bool>> predicate)
    {
        var node = Translate(predicate);
        Assert.True(Render(node).Contains("$expr"));
        Assert.False(MongoQueryLanguageRenderer.IsQueryDialectRenderable(node));
    }

    // String comparison. .NET orders null before every string, so < and <= must match null and missing.

    [Fact]
    public void Compare_greater_over_a_nullable_field_renders_gt()
        => AssertIndexable("{ Maybe: { $gt: 'm' } }", w => string.Compare(w.Maybe, "m") > 0);

    [Fact]
    public void Compare_greater_or_equal_over_a_nullable_field_renders_gte()
        => AssertIndexable("{ Maybe: { $gte: 'm' } }", w => string.Compare(w.Maybe, "m") >= 0);

    [Fact]
    public void Compare_less_over_a_nullable_field_includes_null()
        => AssertIndexable("{ Maybe: { $not: { $gte: 'm' } } }", w => string.Compare(w.Maybe, "m") < 0);

    [Fact]
    public void Compare_less_or_equal_over_a_nullable_field_includes_null()
        => AssertIndexable("{ Maybe: { $not: { $gt: 'm' } } }", w => string.Compare(w.Maybe, "m") <= 0);

    [Fact]
    public void Compare_equality_over_a_nullable_field_renders_eq_and_ne()
    {
        AssertIndexable("{ Maybe: { $eq: 'm' } }", w => string.Compare(w.Maybe, "m") == 0);
        AssertIndexable("{ Maybe: { $ne: 'm' } }", w => string.Compare(w.Maybe, "m") != 0);
    }

    [Fact]
    public void Compare_against_one_and_minus_one_renders_the_equivalent_relation()
    {
        AssertIndexable("{ Maybe: { $gt: 'm' } }", w => string.Compare(w.Maybe, "m") == 1);
        AssertIndexable("{ Maybe: { $not: { $gt: 'm' } } }", w => string.Compare(w.Maybe, "m") != 1);
        AssertIndexable("{ Maybe: { $not: { $gt: 'm' } } }", w => string.Compare(w.Maybe, "m") < 1);
        AssertIndexable("{ Maybe: { $not: { $gte: 'm' } } }", w => string.Compare(w.Maybe, "m") == -1);
        AssertIndexable("{ Maybe: { $gte: 'm' } }", w => string.Compare(w.Maybe, "m") > -1);
    }

    [Fact]
    public void Compare_with_the_field_second_is_mirrored()
    {
        AssertIndexable("{ Maybe: { $not: { $gte: 'm' } } }", w => string.Compare("m", w.Maybe) > 0);
        AssertIndexable("{ Maybe: { $gt: 'm' } }", w => string.Compare("m", w.Maybe) == -1);
    }

    [Fact]
    public void Compare_of_two_fields_stays_expr()
        => AssertExpr(w => string.Compare(w.Maybe, w.Other) > 0);

    [Fact]
    public void Compare_with_a_parameter_picks_the_operator_for_its_value_on_each_execution()
    {
        var maybe = WidgetType().FindProperty(nameof(Widget.Maybe))!;

        void Check(MongoBinaryOperator op, string forValue, string forNull)
        {
            var node = new MongoBinaryExpression(
                op,
                new MongoStringCompareExpression(new MongoFieldExpression(maybe, "Maybe"), new MongoParameterExpression("p", null)),
                new MongoConstantExpression(0, null));
            Assert.True(MongoQueryLanguageRenderer.IsQueryDialectRenderable(node));

            var factory = MongoPipelineFactory.Create([new MongoMatchStage(node)], new MongoQueryLanguageRenderer());
            BsonDocument Build(string? value) => factory.Build(new Dictionary<string, object?> { ["p"] = value })[0];

            Assert.Equal(BsonDocument.Parse("{ $match: { Maybe: " + forValue + " } }"), Build("m"));
            Assert.Equal(BsonDocument.Parse("{ $match: { Maybe: " + forNull + " } }"), Build(null));
            Assert.Equal(BsonDocument.Parse("{ $match: { Maybe: " + forValue + " } }"), Build("m"));
        }

        Check(MongoBinaryOperator.GreaterThan, "{ $gt: 'm' }", "{ $ne: null }");
        Check(MongoBinaryOperator.GreaterThanOrEqual, "{ $gte: 'm' }", "{ $nin: [] }");
        Check(MongoBinaryOperator.LessThan, "{ $not: { $gte: 'm' } }", "{ $in: [] }");
        Check(MongoBinaryOperator.LessThanOrEqual, "{ $not: { $gt: 'm' } }", "{ $eq: null }");
        Check(MongoBinaryOperator.Equal, "{ $eq: 'm' }", "{ $eq: null }");
        Check(MongoBinaryOperator.NotEqual, "{ $ne: 'm' }", "{ $ne: null }");
    }

    [Fact]
    public void Two_parameterized_comparisons_of_one_field_are_not_merged()
    {
        var maybe = WidgetType().FindProperty(nameof(Widget.Maybe))!;
        MongoBinaryExpression Compare(MongoBinaryOperator op, string parameter)
            => new(op,
                new MongoStringCompareExpression(new MongoFieldExpression(maybe, "Maybe"), new MongoParameterExpression(parameter, null)),
                new MongoConstantExpression(0, null));

        var both = new MongoBinaryExpression(
            MongoBinaryOperator.AndAlso, Compare(MongoBinaryOperator.GreaterThan, "a"), Compare(MongoBinaryOperator.LessThan, "b"));
        var factory = MongoPipelineFactory.Create([new MongoMatchStage(both)], new MongoQueryLanguageRenderer());

        Assert.Equal(
            BsonDocument.Parse("{ $match: { $and: [ { Maybe: { $gt: 'c' } }, { Maybe: { $not: { $gte: 'f' } } } ] } }"),
            factory.Build(new Dictionary<string, object?> { ["a"] = "c", ["b"] = "f" })[0]);
    }

    [Fact]
    public void Negated_compare_renders_the_opposite_relation()
    {
        AssertIndexable("{ Maybe: { $not: { $gt: 'm' } } }", w => !(string.Compare(w.Maybe, "m") > 0));
        AssertIndexable("{ Maybe: { $gte: 'm' } }", w => !(string.Compare(w.Maybe, "m") < 0));
    }

    // Modulo.

    [Fact]
    public void Modulo_equal_to_a_constant_renders_mod()
    {
        AssertIndexable("{ Number: { $mod: [23, 13] } }", w => w.Number % 23 == 13);
        AssertIndexable("{ Number: { $mod: [23, 13] } }", w => 13 == w.Number % 23);
        AssertIndexable("{ MaybeNumber: { $mod: [2, 1] } }", w => w.MaybeNumber % 2 == 1);
        AssertIndexable("{ Big: { $mod: [NumberLong(5), NumberLong(-3)] } }", w => w.Big % 5L == -3L);
    }

    [Fact]
    public void Modulo_not_equal_to_a_constant_renders_not_mod()
        => AssertIndexable("{ MaybeNumber: { $not: { $mod: [2, 1] } } }", w => w.MaybeNumber % 2 != 1);

    [Fact]
    public void Negated_modulo_renders_the_complement()
    {
        AssertIndexable("{ Number: { $not: { $mod: [2, 1] } } }", w => !(w.Number % 2 == 1));
        AssertIndexable("{ Number: { $mod: [2, 1] } }", w => !(w.Number % 2 != 1));
    }

    [Fact]
    public void Modulo_without_an_exact_operator_form_stays_expr()
    {
        // The $mod query operator truncates a fractional value first; $mod in an expression does not.
        AssertExpr(w => w.Real % 2 == 1);
        AssertExpr(w => w.Number % 2 > 0);
        AssertExpr(w => w.MaybeNumber % 2 == null);
        AssertExpr(w => w.Number % w.Id == 1);
    }

    [Fact]
    public void Modulo_by_zero_stays_expr()
    {
        var number = WidgetType().FindProperty(nameof(Widget.Number))!;
        var node = new MongoBinaryExpression(
            MongoBinaryOperator.Equal,
            new MongoBinaryExpression(
                MongoBinaryOperator.Modulo, new MongoFieldExpression(number, "Number"), new MongoConstantExpression(0, null)),
            new MongoConstantExpression(1, null));

        Assert.True(Render(node).Contains("$expr"));
        Assert.False(MongoQueryLanguageRenderer.IsQueryDialectRenderable(node));
    }

    // Double negation.

    [Fact]
    public void Double_negated_bool_renders_as_the_bare_bool()
    {
        AssertIndexable("{ Flag: { $eq: true } }", w => !!w.Flag);
        AssertIndexable("{ Flag: { $ne: true } }", w => !!!w.Flag);
    }

    [Fact]
    public void Double_negated_comparison_renders_as_the_comparison()
        => AssertIndexable("{ Number: { $gt: 5 } }", w => !!(w.Number > 5));

    [Fact]
    public void Double_negated_nullable_bool_still_declines()
    {
        Expression<Func<Widget, bool?>> predicate = w => !!w.MaybeFlag;
        Assert.False(new MongoExpressionTranslator(WidgetType()).TryTranslate(
            Expression.Convert(predicate.Body, typeof(bool)), out _));
    }

    // Negated conjunctions: a leaf that gained an operator form must not make a query decline that translated before.

    [Fact]
    public void Negated_conjunction_with_an_expr_only_leaf_still_translates()
    {
        AssertExpr(w => !(w.Number % 2 == 1 && w.Text.Length > 3));
        AssertExpr(w => !(string.Compare(w.Maybe, "m") > 0 || w.Text.Length > 3));
        AssertExpr(w => !(!(w.Number % 2 == 1) && w.Text.Length > 3));
    }

    [Fact]
    public void Negated_conjunction_of_operator_leaves_renders_by_de_morgan()
        => AssertIndexable(
            "{ $or: [ { Number: { $not: { $mod: [2, 1] } } }, { Maybe: { $not: { $gt: 'm' } } }, { Big: { $ne: NumberLong(4) } } ] }",
            w => !(w.Number % 2 == 1 && string.Compare(w.Maybe, "m") > 0 && w.Big == 4L));
}
