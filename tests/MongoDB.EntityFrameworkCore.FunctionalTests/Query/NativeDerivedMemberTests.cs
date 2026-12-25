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
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// Type tests (<c>a is Dog</c>) outside a filter, and members, navigations and owned data of a derived type, reached through a cast
/// (<c>((Dog)a).Bark</c>, <c>(a as Dog).Bark</c>), after <c>OfType</c>, or through a reference to the derived type.
/// </summary>
public class NativeDerivedMemberTests(NativeDerivedMemberTests.Fixture fixture) : IClassFixture<NativeDerivedMemberTests.Fixture>
{
    public class Place
    {
        public int Id { get; set; }
        public string Name { get; set; } = null!;
        public List<Animal> Natives { get; set; } = [];
    }

    public class Charm
    {
        public string Text { get; set; } = null!;
    }

    public class Collar
    {
        public string Color { get; set; } = null!;
        public List<Charm> Charms { get; set; } = [];
    }

    public class Animal
    {
        public int Id { get; set; }
        public string Name { get; set; } = null!;
        public int? BirthplaceId { get; set; }
        public Place? Birthplace { get; set; }
    }

    public class Dog : Animal
    {
        public int Bark { get; set; }
        public string? Trick { get; set; }
        public int? KennelId { get; set; }
        public Place? Kennel { get; set; }
        public Collar? Collar { get; set; }
        public List<Charm> Tags { get; set; } = [];
    }

    public class Puppy : Dog
    {
        public int Weeks { get; set; }
    }

    // Cat and Fox store Mood, Lives and HomeId under the same element names.
    public class Cat : Animal
    {
        public int Lives { get; set; }
        public string? Mood { get; set; }
        public int? HomeId { get; set; }
        public Place? Home { get; set; }
    }

    public class Fox : Animal
    {
        public int Lives { get; set; }
        public string? Mood { get; set; }
        public int? HomeId { get; set; }
        public Place? Home { get; set; }
    }

    public class Visit
    {
        public int Id { get; set; }
        public int? AnimalId { get; set; }
        public Animal? Animal { get; set; }
        public int? GuideId { get; set; }
        public Dog? Guide { get; set; }
    }

    public class LongVisit : Visit
    {
        public int? HelperId { get; set; }
        public Puppy? Helper { get; set; }
    }

    // Every mode answers these the same way.
    private static readonly Dictionary<string, (Func<Zoo, IEnumerable> Query, string Expected)> Shared = new()
    {
        ["filter: is and cast"] = (z => z.Animals.Where(a => a is Dog && ((Dog)a).Bark > 1), "Dog1"),
        ["filter: as"] = (z => z.Animals.Where(a => (a as Dog)!.Bark > 1), "Dog1"),
        ["filter: less than skips rows without the member"] = (z => z.Animals.Where(a => ((Dog)a).Bark < 3), "Puppy3"),
        ["filter: null member"] = (z => z.Animals.Where(a => ((Dog)a).Trick == null), "Cat2,Puppy3,Animal4,Fox5"),
        ["filter: string method"] = (z => z.Animals.Where(a => ((Dog)a).Trick!.StartsWith("s")), "Dog1"),
        ["filter: against a base member"] = (z => z.Animals.Where(a => a is Dog && ((Dog)a).KennelId != a.BirthplaceId), "Dog1"),
        ["filter: navigation through as"] = (z => z.Animals.Where(a => (a as Dog)!.Kennel!.Name == "x"), "Dog1"),
        ["filter: joined row is"] = (z => z.Visits.Where(v => v.Animal is Dog).Select(v => v.Id), "1"),
        ["filter: joined row cast"] = (z => z.Visits.Where(v => ((Dog)v.Animal!).Bark > 1).Select(v => v.Id), "1"),
        ["sort: is"] = (z => z.Animals.OrderBy(a => a is Dog).ThenBy(a => a.Id), "Cat2,Animal4,Fox5,Dog1,Puppy3"),
        ["sort: cast"] = (z => z.Animals.Where(a => a is Dog).OrderBy(a => ((Dog)a).Bark), "Puppy3,Dog1"),
        ["group: is"] = (z => z.Animals.GroupBy(a => a is Dog).Select(g => new { g.Key, N = g.Count() }).AsEnumerable().OrderBy(g => g.Key), "{ Key = False, N = 3 },{ Key = True, N = 2 }"),
        ["group: cast"] = (z => z.Animals.GroupBy(a => ((Dog)a).Trick).Select(g => new { g.Key, N = g.Count() }).AsEnumerable().OrderBy(g => g.Key), "{ Key = , N = 4 },{ Key = sit, N = 1 }"),
        ["aggregate: max"] = (z => new[] { z.Animals.Where(a => a is Dog).Max(a => ((Dog)a).Bark) }, "5"),
        ["aggregate: sum"] = (z => new[] { z.Animals.Sum(a => ((Dog)a).Bark) }, "5"),
        ["project: is"] = (z => z.Animals.Select(a => a is Dog), "True,False,True,False,False"),
        ["project: is a leaf type"] = (z => z.Animals.Select(a => a is Puppy), "False,False,True,False,False"),
        ["project: is not"] = (z => z.Animals.Select(a => !(a is Dog)), "False,True,False,True,True"),
        ["project: is beside a member"] = (z => z.Animals.Select(a => new { a.Id, D = a is Dog }), "{ Id = 1, D = True },{ Id = 2, D = False },{ Id = 3, D = True },{ Id = 4, D = False },{ Id = 5, D = False }"),
        ["project: distinct is"] = (z => z.Animals.Select(a => a is Dog).Distinct().AsEnumerable().OrderBy(d => d), "False,True"),
        ["project: conditional on is"] = (z => z.Animals.Select(a => a is Dog ? ((Dog)a).Bark : -1), "5,-1,0,-1,-1"),
        ["project: cast"] = (z => z.Animals.Where(a => a is Dog).Select(a => new { a.Name, ((Dog)a).Bark, ((Dog)a).Trick }), "{ Name = a, Bark = 5, Trick = sit },{ Name = c, Bark = 0, Trick =  }"),
        ["project: nullable through as"] = (z => z.Animals.Select(a => (int?)(a as Dog)!.Bark), "5,null,0,null,null"),
        ["project: string through cast"] = (z => z.Animals.Select(a => ((Dog)a).Trick), "sit,null,null,null,null"),
        ["project: foreign key"] = (z => z.Animals.Where(a => a is Dog).Select(a => ((Dog)a).KennelId), "1,null"),
        ["project: EF.Property"] = (z => z.Animals.Where(a => a is Dog).Select(a => EF.Property<int>((Dog)a, "Bark")), "5,0"),
        ["project: navigation member"] = (z => z.Animals.Select(a => ((Dog)a).Kennel!.Name), "x,null,null,null,null"),
        ["project: navigation"] = (z => z.Animals.Select(a => ((Dog)a).Kennel), "Place1,null,null,null,null"),
        ["project: joined row is"] = (z => z.Visits.Select(v => v.Animal is Dog), "True,False,False"),
        ["project: joined row cast"] = (z => z.Visits.Select(v => ((Dog)v.Animal!).Trick), "sit,null,null"),
        ["project: joined row as entity"] = (z => z.Visits.Select(v => v.Animal as Dog), "Dog1,null,null"),
        ["project: owned reference"] = (z => z.Animals.AsNoTracking().Select(a => ((Dog)a).Collar), "red(c1),null,null,null,null"),
        ["project: array of members"] = (z => z.Set<Dog>().OrderBy(d => d.Id).Select(d => new object?[] { d.Bark, d.Collar!.Color, d.Name }).AsEnumerable().Select(v => string.Join("|", v)), "5|red|a,0||c"),
        ["project: owned member"] = (z => z.Animals.Select(a => ((Dog)a).Collar!.Color), "red,null,null,null,null"),
        ["OfType: owned data"] = (z => z.Animals.OfType<Dog>().AsNoTracking().Select(d => new { d.Id, d.Tags, d.Collar }).AsEnumerable().Select(d => $"{d.Id}[{string.Join("+", d.Tags.Select(t => t.Text))}]{Show(d.Collar)}"), "1[t1+t2]red(c1),3[]null"),
        ["OfType: navigation"] = (z => z.Animals.OfType<Dog>().Select(d => d.Kennel!.Name), "x,null"),
        ["OfType: two navigations"] = (z => z.Animals.OfType<Dog>().Select(d => new { K = d.Kennel!.Name, B = d.Birthplace!.Name, d.Bark }), "{ K = x, B = y, Bark = 5 },{ K = , B = , Bark = 0 }"),
        ["OfType: navigation filter"] = (z => z.Animals.OfType<Dog>().Where(d => d.Kennel!.Name == "x"), "Dog1"),
        ["OfType: navigation after Take"] = (z => z.Animals.OfType<Dog>().Take(1).Select(d => d.Kennel!.Name), "x"),
        ["OfType: further cast"] = (z => z.Animals.OfType<Dog>().Select(d => new { P = d is Puppy, W = (int?)((Puppy)d).Weeks }), "{ P = False, W =  },{ P = True, W = 4 }"),
        ["derived target: member"] = (z => z.Visits.Select(v => new { v.Id, v.Guide!.Trick, B = (int?)v.Guide.Bark }), "{ Id = 1, Trick = sit, B = 5 },{ Id = 2, Trick = , B =  },{ Id = 3, Trick = , B = 0 }"),
        ["derived target: entity"] = (z => z.Visits.Select(v => v.Guide), "Dog1,null,Puppy3"),
        ["derived target: null check"] = (z => z.Visits.Where(v => v.Guide == null).Select(v => v.Id), "2"),
        ["derived target: filter"] = (z => z.Visits.Where(v => v.Guide!.Trick == "sit").Select(v => v.Id), "1"),
        ["derived target: next navigation"] = (z => z.Set<Visit>().Select(v => v.Guide!.Kennel!.Name).AsEnumerable().OrderBy(n => n), "null,null,x"),
        ["derived target through a cast"] = (z => z.Visits.Select(v => ((LongVisit)v).Helper), "null,Puppy3,null"),
        ["derived target through a cast: null check"] = (z => z.Visits.Where(v => ((LongVisit)v).Helper != null).Select(v => v.Id), "2"),
        // These lost every row without a match: the join to Kennel was an inner join.
        ["Include: cast"] = (z => z.Animals.Include(a => ((Dog)a).Kennel).AsEnumerable().Select(a => Show(a) + Show((a as Dog)?.Kennel)), "Dog1Place1,Cat2null,Puppy3null,Animal4null,Fox5null"),
        ["Include: as"] = (z => z.Animals.Include(a => (a as Dog)!.Kennel).AsNoTracking().AsEnumerable().Select(a => Show(a) + Show((a as Dog)?.Kennel)), "Dog1Place1,Cat2null,Puppy3null,Animal4null,Fox5null"),
        ["Include: string"] = (z => z.Animals.Include("Kennel").AsEnumerable().Select(a => Show(a) + Show((a as Dog)?.Kennel)), "Dog1Place1,Cat2null,Puppy3null,Animal4null,Fox5null"),
        ["Include: count"] = (z => new[] { z.Animals.Include(a => ((Dog)a).Kennel).Count() }, "5"),
        ["Include: beside a base reference"] = (z => z.Animals.Include(a => a.Birthplace).Include(a => ((Dog)a).Kennel).AsNoTracking().AsEnumerable().Select(a => Show(a) + Show(a.Birthplace) + Show((a as Dog)?.Kennel)), "Dog1Place2Place1,Cat2Place1null,Puppy3nullnull,Animal4nullnull,Fox5Place1null"),
        ["Include: OfType"] = (z => z.Animals.OfType<Dog>().Include(d => d.Kennel).Include(d => d.Birthplace).AsNoTracking().AsEnumerable().Select(d => Show(d) + Show(d.Kennel) + Show(d.Birthplace)), "Dog1Place1Place2,Puppy3nullnull"),
        ["Include: sibling with the same navigation name"] = (z => z.Animals.Include(a => ((Cat)a).Home).AsNoTracking().AsEnumerable().Select(a => Show(a) + Show((a as Cat)?.Home) + Show((a as Fox)?.Home)), "Dog1nullnull,Cat2Place2null,Puppy3nullnull,Animal4nullnull,Fox5nullnull"),
        ["Include: siblings with the same navigation name"] = (z => z.Animals.Include(a => ((Cat)a).Home).Include(a => ((Fox)a).Home).AsNoTracking().AsEnumerable().Select(a => Show(a) + Show((a as Cat)?.Home) + Show((a as Fox)?.Home)), "Dog1nullnull,Cat2Place2null,Puppy3nullnull,Animal4nullnull,Fox5nullPlace1"),
        ["Include: past a sibling with the same navigation name"] = (z => z.Animals.Include(a => ((Cat)a).Home!.Natives).AsNoTracking().AsEnumerable().Select(a => Show(a) + Show((a as Cat)?.Home) + (a as Cat)?.Home?.Natives.Count), "Dog1null,Cat2Place21,Puppy3null,Animal4null,Fox5null"),
        ["Include: sibling with the same navigation name after a filter on a reference"] = (z => z.Animals.Where(a => a.Birthplace!.Name == "x").Include(a => ((Cat)a).Home).AsNoTracking().AsEnumerable().Select(a => Show(a) + Show((a as Cat)?.Home) + Show((a as Fox)?.Home)), "Cat2Place2null,Fox5nullnull"),
        ["Include: derived target"] = (z => z.Visits.Include(v => v.Guide).Include(v => v.Animal).AsNoTracking().AsEnumerable().Select(v => v.Id + Show(v.Guide) + Show(v.Animal)), "1Dog1Dog1,2nullCat2,3Puppy3null"),
        ["Include: past a derived target"] = (z => z.Visits.Include(v => v.Guide!.Kennel).AsNoTracking().AsEnumerable().Select(v => v.Id + Show(v.Guide) + Show(v.Guide?.Kennel)), "1Dog1Place1,2nullnull,3Puppy3null"),
        ["Include: derived target through a cast"] = (z => z.Visits.Include(v => ((LongVisit)v).Helper).AsEnumerable().Select(v => v.Id + Show((v as LongVisit)?.Helper)), "1null,2Puppy3,3null"),
    };

    // The driver's LINQ provider throws for these, or answers them wrongly: it compares a missing member as less than any number, reads
    // the element a sibling type stores under the same name, and reports an absent joined row as an entity.
    private static readonly Dictionary<string, (Func<Zoo, IEnumerable> Query, string Expected)> NativeOnly = new()
    {
        ["filter: less than a field"] = (z => z.Animals.Where(a => ((Dog)a).Bark < a.Id), "Puppy3"),
        ["filter: owned collection"] = (z => z.Animals.Where(a => ((Dog)a).Tags.Any(t => t.Text == "t1")), "Dog1"),
        ["filter: as is null"] = (z => z.Animals.Where(a => (a as Dog) == null), "Cat2,Animal4,Fox5"),
        ["filter: as is not null"] = (z => z.Animals.Where(a => (a as Dog) != null), "Dog1,Puppy3"),
        ["filter: joined row as is null"] = (z => z.Visits.Where(v => (v.Animal as Dog) == null).Select(v => v.Id), "2,3"),
        ["project: as is null"] = (z => z.Animals.Select(a => (a as Dog) == null), "False,True,False,True,True"),
        ["group: maximum"] = (z => z.Animals.Where(a => a is Dog).GroupBy(a => a.Name).Select(g => new { g.Key, M = g.Max(a => ((Dog)a).Bark) }).AsEnumerable().OrderBy(g => g.Key), "{ Key = a, M = 5 },{ Key = c, M = 0 }"),
        ["group: nullable maximum"] = (z => z.Animals.GroupBy(a => a.Name).Select(g => new { g.Key, M = g.Max(a => (int?)((Dog)a).Bark) }).AsEnumerable().OrderBy(g => g.Key).Take(2), "{ Key = a, M = 5 },{ Key = b, M =  }"),
        ["project: comparison"] = (z => z.Animals.Select(a => ((Dog)a).Bark < 3), "False,False,True,False,False"),
        ["project: conditional on a comparison"] = (z => z.Animals.Select(a => ((Dog)a).Bark < 3 ? "low" : "other"), "other,other,low,other,other"),
        ["project: absent joined row is the base type"] = (z => z.Visits.Select(v => v.Animal is Animal), "True,True,False"),
        ["project: is beside the entity"] = (z => z.Animals.Select(a => new { a, D = a is Dog }).AsEnumerable().Select(x => Show(x.a) + x.D), "Dog1True,Cat2False,Puppy3True,Animal4False,Fox5False"),
        ["project: distinct cast"] = (z => z.Animals.Select(a => ((Dog)a).Trick).Distinct().AsEnumerable().OrderBy(t => t), "null,sit"),
        ["shared element: project"] = (z => z.Animals.Select(a => (a as Cat)!.Mood), "null,calm,null,null,null"),
        ["shared element: foreign key"] = (z => z.Animals.Select(a => new { a.Id, ((Fox)a).HomeId }), "{ Id = 1, HomeId =  },{ Id = 2, HomeId =  },{ Id = 3, HomeId =  },{ Id = 4, HomeId =  },{ Id = 5, HomeId = 1 }"),
        ["shared element: conditional"] = (z => z.Animals.Select(a => a is Fox ? ((Fox)a).Lives : -1), "-1,-1,-1,-1,1"),
        ["shared element: nullable"] = (z => z.Animals.Select(a => (int?)((Fox)a).Lives), "null,null,null,null,1"),
        ["shared element: filter"] = (z => z.Animals.Where(a => ((Fox)a).Mood == null), "Dog1,Cat2,Puppy3,Animal4"),
        ["shared element: string method"] = (z => z.Animals.Where(a => ((Fox)a).Mood!.StartsWith("c")), ""),
        ["shared element: sort"] = (z => z.Set<Animal>().OrderByDescending(a => ((Fox)a).Mood).ThenBy(a => a.Id), "Fox5,Dog1,Cat2,Puppy3,Animal4"),

        // One expression over several documents of a joined row (#217)
        ["joined rows: as is null"] = (z => z.Visits.Where(v => (v.Animal as Dog) == null || v.Guide == null).Select(v => v.Id), "2,3"),
        ["joined rows: as is not null"] = (z => z.Visits.Where(v => (v.Animal as Dog) != null || v.Guide!.Bark == 7).Select(v => v.Id), "1"),
        ["joined rows: is"] = (z => z.Visits.Where(v => v.Animal is Dog || v.Guide!.Trick == "none").Select(v => v.Id), "1"),
        ["joined rows: is not"] = (z => z.Visits.Where(v => !(v.Animal is Dog) || v.Guide!.Trick == "none").Select(v => v.Id), "2,3"),
        ["joined rows: is the base type"] = (z => z.Visits.Where(v => v.Animal is Animal || v.Guide!.Trick == "none").Select(v => v.Id), "1,2"),
        ["joined rows: cast members are equal"] = (z => z.Visits.Where(v => ((Dog)v.Animal!).Bark == v.Guide!.Bark).Select(v => v.Id), "1,2"),
        ["joined rows: cast members differ"] = (z => z.Visits.Where(v => ((Dog)v.Animal!).Bark != v.Guide!.Bark).Select(v => v.Id), "3"),
        ["joined rows: cast member is less"] = (z => z.Visits.Where(v => ((Dog)v.Animal!).Bark < v.Guide!.Bark + 1).Select(v => v.Id), "1"),
        ["joined rows: cast root member"] = (z => z.Visits.Where(v => ((LongVisit)v).HelperId == v.Animal!.Id + 1).Select(v => v.Id), "2"),
        ["joined rows: OfType member"] = (z => z.Visits.OfType<LongVisit>().Where(v => v.HelperId == v.Animal!.Id + 1).Select(v => v.Id), "2"),
        ["joined rows: owned data"] = (z => z.Visits.Where(v => ((Dog)v.Animal!).Collar!.Color == "red" || v.Guide == null).Select(v => v.Id), "1,2"),
        ["joined rows: owned collection"] = (z => z.Visits.Where(v => ((Dog)v.Animal!).Tags.Any(t => t.Text == "t1") || v.Guide == null).Select(v => v.Id), "1,2"),
        ["joined rows: shared element"] = (z => z.Visits.Where(v => ((Fox)v.Animal!).Mood == v.Guide!.Trick).Select(v => v.Id), "2,3"),
        ["joined rows: project a cast"] = (z => z.Visits.Select(v => ((Dog)v.Animal!).Trick + "/" + v.Guide!.Trick), "sit/sit,/,/"),
        ["joined rows: project a type test"] = (z => z.Visits.Select(v => v.Animal is Dog == (v.Guide != null)), "True,True,False"),
    };

    public static readonly TheoryData<string> SharedNames = new(Shared.Keys);
    public static readonly TheoryData<string> NativeOnlyNames = new(NativeOnly.Keys);

    [Theory]
    [MemberData(nameof(SharedNames))]
    public void Reads_a_derived_type(string name)
    {
        var (query, expected) = Shared[name];
        Assert.Equal(expected, Run(query, MongoQueryProvider.NativeOnly));
        Assert.Equal(expected, Run(query, MongoQueryProvider.Native));
        Assert.Equal(expected, Run(query, MongoQueryProvider.DriverLinq));
    }

    [Theory]
    [MemberData(nameof(NativeOnlyNames))]
    public void Reads_a_derived_type_where_driver_LINQ_does_not(string name)
    {
        var (query, expected) = NativeOnly[name];
        Assert.Equal(expected, Run(query, MongoQueryProvider.NativeOnly));
        Assert.Equal(expected, Run(query, MongoQueryProvider.Native));
    }

    [Fact]
    public void A_non_nullable_group_key_that_some_rows_do_not_have_throws()
        => Assert.Throws<InvalidOperationException>(() => Run(
            z => z.Animals.GroupBy(a => ((Dog)a).Bark).Select(g => new { g.Key, N = g.Count() }), MongoQueryProvider.NativeOnly));

    [Fact]
    public void A_non_nullable_group_maximum_of_a_group_without_the_member_throws()
        => Assert.Throws<InvalidOperationException>(() => Run(
            z => z.Animals.GroupBy(a => a.Name).Select(g => new { g.Key, M = g.Max(a => ((Dog)a).Bark) }), MongoQueryProvider.NativeOnly));

    [Fact]
    public void A_non_nullable_member_that_shares_an_element_throws_for_a_row_of_the_other_type()
        => Assert.Throws<InvalidOperationException>(() => Run(z => z.Animals.Select(a => ((Fox)a).Lives), MongoQueryProvider.NativeOnly));

    // Either would read the element of a cat.
    [Fact]
    public void A_join_or_a_sorted_Include_keyed_on_an_element_a_sibling_type_stores_is_refused()
    {
        Assert.Throws<NativeTranslationNotSupportedException>(() => Run(
            z => z.Animals.Join(z.Set<Visit>(), a => ((Fox)a).HomeId, v => (int?)v.Id, (a, v) => new { A = a.Id, V = v.Id }), MongoQueryProvider.NativeOnly));
        foreach (var mode in new[] { MongoQueryProvider.NativeOnly, MongoQueryProvider.Native, MongoQueryProvider.DriverLinq })
        {
            Assert.ThrowsAny<InvalidOperationException>(() => Run(
                z => z.Set<Place>().Include(p => p.Natives.OrderByDescending(a => (a as Fox)!.Lives).Take(1)), mode));
        }
    }

    // The fallback looks the joined entities up without the filter, which returned the entities it hides.
    [Fact]
    public void The_fallback_refuses_a_reference_chain_with_a_query_filter()
    {
        foreach (var mode in new[] { MongoQueryProvider.NativeOnly, MongoQueryProvider.Native, MongoQueryProvider.DriverLinq })
        {
            using var zoo = fixture.CreateFilteredContext(mode);
            Assert.Throws<NativeTranslationNotSupportedException>(() => zoo.Visits.Include(v => v.Guide!.Kennel).ToList());
            Assert.Throws<NativeTranslationNotSupportedException>(() => zoo.Visits.Include(v => v.Guide).Include(v => v.Animal).ToList());
            Assert.Throws<NativeTranslationNotSupportedException>(() => zoo.Visits.Select(v => v.Guide!.Kennel!.Name).ToList());
        }
    }

    // The cast is null for an animal that is not a dog, which a comparison of the keys would ignore.
    [Fact]
    public void Comparing_a_cast_joined_entity_with_another_is_refused()
    {
        Assert.Throws<NativeTranslationNotSupportedException>(() => Run(
            z => z.Visits.Where(v => (v.Animal as Dog) == v.Guide).Select(v => v.Id), MongoQueryProvider.NativeOnly));
        Assert.Throws<NativeTranslationNotSupportedException>(() => Run(
            z => z.Visits.Where(v => (Dog)v.Animal! == v.Guide || v.Id == 99).Select(v => v.Id), MongoQueryProvider.NativeOnly));
    }

    // An owned type's key is not stored with it. It is the key of its owner.
    [Fact]
    public void The_key_of_an_owned_type_is_read_from_its_owner()
        => Assert.Equal(
            Run(z => z.Set<Dog>().Where(d => d.Collar != null).OrderBy(d => d.Id).Select(d => d.Id), MongoQueryProvider.NativeOnly),
            Run(z => z.Set<Dog>().Where(d => d.Collar != null).OrderBy(d => d.Id).Select(d => EF.Property<int>(d.Collar!, "DogId")),
                MongoQueryProvider.NativeOnly));

    // Its $lookup would also match the home of a cat, so it is not translated natively.
    [Fact]
    public void A_navigation_keyed_on_an_element_a_sibling_type_stores_is_refused()
        => Assert.Throws<NativeTranslationNotSupportedException>(() => Run(
            z => z.Animals.Select(a => ((Fox)a).Home!.Name), MongoQueryProvider.NativeOnly));

    private string Run(Func<Zoo, IEnumerable> query, MongoQueryProvider mode)
    {
        using var zoo = fixture.CreateContext(mode);
        return string.Join(",", query(zoo).Cast<object?>().Select(Show));
    }

    private static string Show(object? value)
        => value switch
        {
            null => "null",
            Animal animal => animal.GetType().Name + animal.Id,
            Place place => "Place" + place.Id,
            Collar collar => $"{collar.Color}({string.Join("+", collar.Charms.Select(c => c.Text))})",
            _ => value.ToString()!
        };

    public class FilteredZoo(DbContextOptions options) : Zoo(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<Animal>().HasQueryFilter(a => a.Name != "a");
        }
    }

    public class Zoo(DbContextOptions options) : DbContext(options)
    {
        public IQueryable<Animal> Animals => Set<Animal>().OrderBy(a => a.Id);
        public IQueryable<Visit> Visits => Set<Visit>().OrderBy(v => v.Id);

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Place>().ToCollection("places");
            modelBuilder.Entity<Animal>(b =>
            {
                b.ToCollection("animals");
                b.HasOne(a => a.Birthplace).WithMany(p => p.Natives).HasForeignKey(a => a.BirthplaceId);
            });
            modelBuilder.Entity<Dog>(b =>
            {
                b.HasOne(d => d.Kennel).WithMany().HasForeignKey(d => d.KennelId);
                b.OwnsOne(d => d.Collar, c => c.OwnsMany(x => x.Charms));
                b.OwnsMany(d => d.Tags);
            });
            modelBuilder.Entity<Puppy>();
            modelBuilder.Entity<Cat>().HasOne(c => c.Home).WithMany().HasForeignKey(c => c.HomeId);
            modelBuilder.Entity<Fox>().HasOne(f => f.Home).WithMany().HasForeignKey(f => f.HomeId);
            modelBuilder.Entity<Visit>(b =>
            {
                b.ToCollection("visits");
                b.HasOne(v => v.Animal).WithMany().HasForeignKey(v => v.AnimalId);
                b.HasOne(v => v.Guide).WithMany().HasForeignKey(v => v.GuideId);
            });
            modelBuilder.Entity<LongVisit>().HasOne(v => v.Helper).WithMany().HasForeignKey(v => v.HelperId);
        }
    }

    public class Fixture : TemporaryDatabaseFixture
    {
        public override async ValueTask InitializeAsync()
        {
            await base.InitializeAsync();

            Insert("places",
                "{ _id: 1, Name: 'x' }",
                "{ _id: 2, Name: 'y' }");
            Insert("animals",
                "{ _id: 1, _t: 'Dog', Name: 'a', Bark: 5, Trick: 'sit', KennelId: 1, BirthplaceId: 2, Collar: { Color: 'red', Charms: [{ Text: 'c1' }] }, Tags: [{ Text: 't1' }, { Text: 't2' }] }",
                "{ _id: 2, _t: 'Cat', Name: 'b', Mood: 'calm', Lives: 9, HomeId: 2, BirthplaceId: 1 }",
                "{ _id: 3, _t: 'Puppy', Name: 'c', Bark: 0, Trick: null, KennelId: null, BirthplaceId: null, Weeks: 4, Tags: [] }",
                "{ _id: 4, _t: 'Animal', Name: 'd' }",
                "{ _id: 5, _t: 'Fox', Name: 'e', Mood: 'sly', Lives: 1, HomeId: 1, BirthplaceId: 1 }");
            // Visit 2's guide is a cat, and visit 3's helper is a dog but not a puppy, so neither reference has a match.
            Insert("visits",
                "{ _id: 1, _t: 'Visit', AnimalId: 1, GuideId: 1 }",
                "{ _id: 2, _t: 'LongVisit', AnimalId: 2, GuideId: 2, HelperId: 3 }",
                "{ _id: 3, _t: 'LongVisit', AnimalId: null, GuideId: 3, HelperId: 1 }");
        }

        private void Insert(string collection, params string[] documents)
            => MongoDatabase.GetCollection<BsonDocument>(collection).InsertMany(documents.Select(BsonDocument.Parse));

        public Zoo CreateContext(MongoQueryProvider mode)
            => new(CreateOptions(mode));

        public FilteredZoo CreateFilteredContext(MongoQueryProvider mode)
            => new(CreateOptions(mode));

        private DbContextOptions CreateOptions(MongoQueryProvider mode)
            => new DbContextOptionsBuilder()
                .ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
                .UseMongoDB(Client, MongoDatabase.DatabaseNamespace.DatabaseName, o => o.UseQueryProvider(mode)).Options;
    }
}
