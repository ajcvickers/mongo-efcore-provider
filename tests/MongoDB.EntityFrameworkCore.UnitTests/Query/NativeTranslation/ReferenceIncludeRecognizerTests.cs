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

using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using MongoDB.EntityFrameworkCore.Query.Visitors;
using MongoDB.EntityFrameworkCore.UnitTests.TestUtilities;
using Xunit;

namespace MongoDB.EntityFrameworkCore.UnitTests.Query.NativeTranslation;

/// <summary>
/// <c>TryGetJoinedIncludes</c>: which join each include in a selector reads, by its position in the <c>Outer</c>/<c>Inner</c> chain. The trees are
/// those nav-expansion produces. What can be translated is decided afterwards, and covered by <c>IncludeShapeTests</c>.
/// </summary>
public class ReferenceIncludeRecognizerTests
{
    [Fact]
    public void A_reference_reads_its_join()
    {
        var tree = new Tree(joinCount: 1);

        AssertIncludes(tree, tree.Include(tree.Scope(0), "Mid", tree.Scope(1)), entityScope: 0, references: [1]);
    }

    [Fact]
    public void Sibling_references_read_their_own_joins_also_with_one_target()
    {
        var tree = new Tree(joinCount: 2);

        AssertIncludes(
            tree, tree.Include(tree.Include(tree.Scope(0), "Mid", tree.Scope(1)), "SecondMid", tree.Scope(2)), entityScope: 0, references: [2, 1]);
    }

    [Fact]
    public void A_reference_below_a_reference_reads_the_later_join()
    {
        var tree = new Tree(joinCount: 2);

        AssertIncludes(
            tree, tree.Include(tree.Scope(0), "Mid", tree.Include(tree.Scope(1), "Leaf", tree.Scope(2))), entityScope: 0, references: [2, 1]);
    }

    [Fact]
    public void Siblings_below_a_reference_are_found()
    {
        var tree = new Tree(joinCount: 3);
        var mid = tree.Include(tree.Include(tree.Scope(1), "Leaf", tree.Scope(2)), "OtherLeaf", tree.Scope(3));

        AssertIncludes(tree, tree.Include(tree.Scope(0), "Mid", mid), entityScope: 0, references: [3, 2, 1]);
    }

    [Fact]
    public void Any_number_of_collections_is_found_at_any_level()
    {
        var tree = new Tree(joinCount: 1);
        var mid = tree.Include(tree.Scope(1), "Leaves", tree.Collection("Leaves"));
        var root = tree.Include(tree.Include(tree.Scope(0), "Kids", tree.Collection("Kids")), "Others", tree.Collection("Others"));

        AssertIncludes(tree, tree.Include(root, "Mid", mid), entityScope: 0, references: [1], collections: ["Leaves", "Others", "Kids"]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void The_joins_of_the_query_itself_are_left_over(int entityScope)
    {
        // Two joins, and an Include of the entity from either side: only the third join is the Include's.
        var tree = new Tree(joinCount: 3);

        AssertIncludes(tree, tree.Include(tree.Scope(entityScope), "Mid", tree.Scope(3)), entityScope, references: [3]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_owned_entity_is_transparent(bool ownedOutside)
    {
        var tree = new Tree(joinCount: 2);
        var owned = tree.Collection("Owned");
        var mid = ownedOutside
            ? tree.Include(tree.Include(tree.Scope(1), "Leaf", tree.Scope(2)), "Owned", owned)
            : tree.Include(tree.Include(tree.Scope(1), "Owned", owned), "Leaf", tree.Scope(2));

        AssertIncludes(tree, tree.Include(tree.Scope(0), "Mid", mid), entityScope: 0, references: [2, 1]);
    }

    [Fact]
    public void A_reference_of_an_owned_entity_is_found()
    {
        var tree = new Tree(joinCount: 2);
        var owned = tree.Include(tree.Collection("Owned"), "OwnedLeaf", tree.Scope(2));

        AssertIncludes(
            tree, tree.Include(tree.Scope(0), "Mid", tree.Include(tree.Scope(1), "Owned", owned)), entityScope: 0, references: [2, 1]);
    }

    [Fact]
    public void Owned_entities_only_are_not_includes_of_a_join()
    {
        var tree = new Tree(joinCount: 1);

        Assert.Null(tree.Recognize(tree.Include(tree.Scope(1), "Owned", tree.Collection("Owned"))));
    }

    [Fact]
    public void Two_includes_that_read_one_join_are_declined()
    {
        var tree = new Tree(joinCount: 1);

        Assert.Null(tree.Recognize(tree.Include(tree.Include(tree.Scope(0), "Mid", tree.Scope(1)), "SecondMid", tree.Scope(1))));
    }

    [Fact]
    public void A_reference_that_reads_the_root_is_declined()
    {
        var tree = new Tree(joinCount: 1);

        Assert.Null(tree.Recognize(tree.Include(tree.Scope(1), "Mid", tree.Scope(0))));
    }

    [Fact]
    public void A_reference_that_reads_something_else_is_declined()
    {
        var tree = new Tree(joinCount: 1);

        Assert.Null(tree.Recognize(tree.Include(tree.Scope(0), "Mid", Expression.Constant(null, typeof(Mid)))));
    }

    [Fact]
    public void A_selector_without_a_join_is_declined()
    {
        var tree = new Tree(joinCount: 0);
        var root = Expression.Parameter(typeof(Root), "r");

        Assert.Null(
            MongoQueryableMethodTranslatingExpressionVisitor.TryGetJoinedIncludes(
                Expression.Lambda(tree.Include(root, "Kids", tree.Collection("Kids")), root), joinCount: 0));
    }

    private static void AssertIncludes(
        Tree tree, Expression body, int entityScope, int[] references, string[]? collections = null)
    {
        var includes = tree.Recognize(body);

        Assert.NotNull(includes);
        Assert.Equal(entityScope, includes.EntityScope);
        Assert.Equal(references.Order(), includes.ReferenceScopes.Order());
        Assert.Equal((collections ?? []).Order(), includes.Collections.Select(include => include.Navigation.Name).Order());
    }

    private class Root
    {
        public int Id { get; set; }
        public int MidId { get; set; }
        public Mid? Mid { get; set; }
        public int SecondMidId { get; set; }
        public Mid? SecondMid { get; set; }
        public List<Kid>? Kids { get; set; }
        public List<Other>? Others { get; set; }
    }

    private class Mid
    {
        public int Id { get; set; }
        public int LeafId { get; set; }
        public Leaf? Leaf { get; set; }
        public int OtherLeafId { get; set; }
        public Leaf? OtherLeaf { get; set; }
        public List<Twig>? Leaves { get; set; }
        public Owned? Owned { get; set; }
    }

    private class Owned
    {
        public int OwnedLeafId { get; set; }
        public Leaf? OwnedLeaf { get; set; }
    }

    private class Leaf
    {
        public int Id { get; set; }
    }

    private class Twig
    {
        public int Id { get; set; }
    }

    private class Kid
    {
        public int Id { get; set; }
    }

    private class Other
    {
        public int Id { get; set; }
    }

    // Close enough to EF's TransparentIdentifier<TOuter, TInner> for the recognizer: Outer/Inner and the type name.
    private class TransparentIdentifier<TOuter, TInner>
    {
        public TOuter Outer { get; set; } = default!;
        public TInner Inner { get; set; } = default!;
    }

    private sealed class Tree
    {
        private static readonly IModel Model = BuildModel();
        private readonly int _joinCount;
        private readonly ParameterExpression _parameter;

        public Tree(int joinCount)
        {
            _joinCount = joinCount;
            var type = typeof(Root);
            for (var i = 0; i < joinCount; i++)
            {
                type = typeof(TransparentIdentifier<,>).MakeGenericType(type, typeof(Mid));
            }

            _parameter = Expression.Parameter(type, "ti");
        }

        /// <summary>The root (0), or the entity of a join, as nav-expansion reads it.</summary>
        public Expression Scope(int scope)
        {
            Expression result = _parameter;
            for (var i = _joinCount; i > scope; i--)
            {
                result = Expression.Property(result, "Outer");
            }

            return scope == 0 ? result : Expression.Property(result, "Inner");
        }

        /// <summary>What an include of a collection or of an owned entity reads: nothing that is recognized as a join.</summary>
        public Expression Collection(string navigation)
            => Expression.Constant(null, Find(navigation).ClrType);

        public Expression Include(Expression entity, string navigation, Expression navigationExpression)
            => new IncludeExpression(entity, navigationExpression, Find(navigation));

        public MongoQueryableMethodTranslatingExpressionVisitor.JoinedIncludes? Recognize(Expression body)
            => MongoQueryableMethodTranslatingExpressionVisitor.TryGetJoinedIncludes(Expression.Lambda(body, _parameter), _joinCount);

        private static INavigation Find(string name)
            => Model.GetEntityTypes().SelectMany(type => type.GetDeclaredNavigations()).Single(navigation => navigation.Name == name);

        private static IModel BuildModel()
        {
            using var db = SingleEntityDbContext.Create<Root>(builder =>
            {
                builder.Entity<Leaf>();
                builder.Entity<Twig>();
                builder.Entity<Kid>();
                builder.Entity<Other>();
                builder.Entity<Mid>(b =>
                {
                    b.HasOne(m => m.Leaf).WithMany().HasForeignKey(m => m.LeafId);
                    b.HasOne(m => m.OtherLeaf).WithMany().HasForeignKey(m => m.OtherLeafId);
                    b.HasMany(m => m.Leaves).WithOne();
                    b.OwnsOne(m => m.Owned, o => o.HasOne(x => x.OwnedLeaf).WithMany().HasForeignKey(x => x.OwnedLeafId));
                });
                builder.Entity<Root>(b =>
                {
                    b.HasOne(r => r.Mid).WithMany().HasForeignKey(r => r.MidId);
                    b.HasOne(r => r.SecondMid).WithMany().HasForeignKey(r => r.SecondMidId);
                    b.HasMany(r => r.Kids).WithOne();
                    b.HasMany(r => r.Others).WithOne();
                });
            });

            return db.Model;
        }
    }
}
