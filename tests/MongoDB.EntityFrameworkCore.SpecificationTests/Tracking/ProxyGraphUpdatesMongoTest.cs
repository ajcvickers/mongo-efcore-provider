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

using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.TestUtilities;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;

namespace MongoDB.EntityFrameworkCore.SpecificationTests.Tracking;

public class ProxyGraphUpdatesMongoTest(ProxyGraphUpdatesMongoTest.ProxyGraphUpdatesMongoFixture fixture)
    : ProxyGraphUpdatesTestBase<ProxyGraphUpdatesMongoTest.ProxyGraphUpdatesMongoFixture>(fixture)
{
    // EF isolates each test by beginning a transaction on one context and never committing it. A second context the test creates joins
    // that transaction through this hook (#77, #87); it only participates, so disposing it does not end the transaction. Nothing is
    // reseeded: the rolled-back transaction leaves the fixture's seed data and the model's indexes as they were.
    protected override void UseTransaction(DatabaseFacade facade, IDbContextTransaction transaction)
        => facade.UseTransaction(transaction);

#if EF11
    private readonly object? _ef11Skips = Ef11TestSkips.SkipIfListed("xUnit v3 (EF11) cannot hide this non-virtual upstream test; it fails here for the reasons in EF-X102 (see the New-method override on EF8 to EF10)", "Can_attach_full_optional_graph_of_duplicates", "Can_attach_full_required_AK_graph_of_duplicates", "Can_attach_full_required_composite_graph_of_duplicates", "Can_attach_full_required_graph_of_duplicates", "Can_attach_full_required_non_PK_AK_graph_of_duplicates", "Can_attach_full_required_non_PK_graph_of_duplicates", "Can_attach_full_required_one_to_many_graph_of_duplicates");
#endif

    protected override bool DoesLazyLoading => true;

    protected override bool DoesChangeTracking => true;

    public class ProxyGraphUpdatesMongoFixture : ProxyGraphUpdatesFixtureBase
    {
        private ITestStoreFactory? _testStoreFactory;

        protected override string StoreName { get; } = TestDatabaseNamer.GetUniqueDatabaseName("ProxyGraphUpdates");

        public TestServer TestServer { get; private set; } = null!;

        public override async LifetimeTask InitializeAsync()
        {
            TestServer = await TestServer.GetOrInitializeTestServerAsync(MongoCondition.None);
            _testStoreFactory = new MongoTestStoreFactory(TestServer, pinDefaultQueryProvider: true);

            await base.InitializeAsync();
        }

        protected override ITestStoreFactory TestStoreFactory
            => _testStoreFactory!;

        protected override IServiceCollection AddServices(IServiceCollection serviceCollection)
            => base.AddServices(serviceCollection).AddEntityFrameworkProxies();

        public override DbContextOptionsBuilder AddOptions(DbContextOptionsBuilder builder)
            => base.AddOptions(builder)
                .UseLazyLoadingProxies()
                .UseChangeTrackingProxies()
#if EF11
                // EF11 reports this model validation warning before the relationship errors the other versions hit first.
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.ShadowForeignKeyPropertyCreated))
#endif
                ;

        protected override void OnModelCreating(ModelBuilder modelBuilder, DbContext context)
        {
            base.OnModelCreating(modelBuilder, context);
            MongoSpecModelHelpers.MapSingleKeysToId(modelBuilder, generateIntegerKeys: true);
            MongoSpecModelHelpers.RelaxNullableUniqueIndexes(modelBuilder);
            modelBuilder.RelaxUniqueForeignKeyIndexes();
        }
    }

    public override Task Avoid_nulling_shared_FK_property_when_deleting()
        => base.Avoid_nulling_shared_FK_property_when_deleting();

    public override Task Avoid_nulling_shared_FK_property_when_nulling_navigation(bool nullPrincipal)
        => base.Avoid_nulling_shared_FK_property_when_nulling_navigation(nullPrincipal);

    // Fails: System.InvalidOperationException : The LINQ expression 'DbSet<Root>() EF-X901
    public override Task Can_attach_full_optional_AK_graph_of_duplicates()
        => SpecFails.ThrowsAsync(() => base.Can_attach_full_optional_AK_graph_of_duplicates());

#if EF10
    public override Task Can_attach_full_optional_graph_of_duplicates()
        => base.Can_attach_full_optional_graph_of_duplicates();
#else
    // Fails: Relationship discovery between root entity types fails at model build EF-X102
    public override Task Can_attach_full_optional_graph_of_duplicates()
        => SpecFails.ThrowsAsync<global::System.InvalidOperationException>(() => base.Can_attach_full_optional_graph_of_duplicates(), "Unable to determine the relationship represented by navigation 'RecordCar.Owner' of type '");
#endif

#if EF10
    // Fails: System.InvalidOperationException : The LINQ expression 'DbSet<Root>() EF-X901
    public override Task Can_attach_full_required_AK_graph_of_duplicates()
        => SpecFails.ThrowsAsync(() => base.Can_attach_full_required_AK_graph_of_duplicates());
#else
    // Fails: Relationship discovery between root entity types fails at model build EF-X102
    public override Task Can_attach_full_required_AK_graph_of_duplicates()
        => SpecFails.ThrowsAsync<global::System.InvalidOperationException>(() => base.Can_attach_full_required_AK_graph_of_duplicates(), "Unable to determine the relationship represented by navigation 'RecordCar.Owner' of type '");
#endif

#if EF10
    public override Task Can_attach_full_required_composite_graph_of_duplicates()
        => base.Can_attach_full_required_composite_graph_of_duplicates();
#else
    // Fails: Relationship discovery between root entity types fails at model build EF-X102
    public override Task Can_attach_full_required_composite_graph_of_duplicates()
        => SpecFails.ThrowsAsync<global::System.InvalidOperationException>(() => base.Can_attach_full_required_composite_graph_of_duplicates(), "Unable to determine the relationship represented by navigation 'RecordCar.Owner' of type '");
#endif

#if EF10
    public override Task Can_attach_full_required_graph_of_duplicates()
        => base.Can_attach_full_required_graph_of_duplicates();
#else
    // Fails: Relationship discovery between root entity types fails at model build EF-X102
    public override Task Can_attach_full_required_graph_of_duplicates()
        => SpecFails.ThrowsAsync<global::System.InvalidOperationException>(() => base.Can_attach_full_required_graph_of_duplicates(), "Unable to determine the relationship represented by navigation 'RecordCar.Owner' of type '");
#endif

#if EF10
    public override Task Can_attach_full_required_non_PK_AK_graph_of_duplicates()
        => base.Can_attach_full_required_non_PK_AK_graph_of_duplicates();
#else
    // Fails: Relationship discovery between root entity types fails at model build EF-X102
    public override Task Can_attach_full_required_non_PK_AK_graph_of_duplicates()
        => SpecFails.ThrowsAsync<global::System.InvalidOperationException>(() => base.Can_attach_full_required_non_PK_AK_graph_of_duplicates(), "Unable to determine the relationship represented by navigation 'RecordCar.Owner' of type '");
#endif

#if EF10
    public override Task Can_attach_full_required_non_PK_graph_of_duplicates()
        => base.Can_attach_full_required_non_PK_graph_of_duplicates();
#else
    // Fails: Relationship discovery between root entity types fails at model build EF-X102
    public override Task Can_attach_full_required_non_PK_graph_of_duplicates()
        => SpecFails.ThrowsAsync<global::System.InvalidOperationException>(() => base.Can_attach_full_required_non_PK_graph_of_duplicates(), "Unable to determine the relationship represented by navigation 'RecordCar.Owner' of type '");
#endif

#if EF10
    public override Task Can_attach_full_required_one_to_many_graph_of_duplicates()
        => base.Can_attach_full_required_one_to_many_graph_of_duplicates();
#else
    // Fails: Relationship discovery between root entity types fails at model build EF-X102
    public override Task Can_attach_full_required_one_to_many_graph_of_duplicates()
        => SpecFails.ThrowsAsync<global::System.InvalidOperationException>(() => base.Can_attach_full_required_one_to_many_graph_of_duplicates(), "Unable to determine the relationship represented by navigation 'RecordCar.Owner' of type '");
#endif

#if EF10
    // Fails: Query translates natively but returns different data than the expected result EF-X600
    public override Task Can_use_record_proxies_with_base_types_to_load_collection()
        => SpecFails.ThrowsAsync<global::Xunit.Sdk.EqualException>(() => base.Can_use_record_proxies_with_base_types_to_load_collection());
#else
    // Fails: Query translates natively but returns different data than the expected result EF-X600
    public override Task Can_use_record_proxies_with_base_types_to_load_collection()
        => SpecFails.ThrowsAsync<global::Xunit.Sdk.EqualException>(() => base.Can_use_record_proxies_with_base_types_to_load_collection());
#endif

    public override Task Can_use_record_proxies_with_base_types_to_load_reference()
        => base.Can_use_record_proxies_with_base_types_to_load_reference();

    public override Task No_fixup_to_Deleted_entities()
        => base.No_fixup_to_Deleted_entities();

    public override Task Optional_many_to_one_dependents_are_orphaned(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => base.Optional_many_to_one_dependents_are_orphaned(cascadeDeleteTiming, deleteOrphansTiming);

    // Fails: Query translates natively but returns different data than the expected result EF-X600
    public override Task Optional_many_to_one_dependents_are_orphaned_in_store(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => SpecFails.ThrowsAsync<global::Xunit.Sdk.TrueException>(() => base.Optional_many_to_one_dependents_are_orphaned_in_store(cascadeDeleteTiming, deleteOrphansTiming));

    public override Task Optional_many_to_one_dependents_are_orphaned_starting_detached(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => base.Optional_many_to_one_dependents_are_orphaned_starting_detached(cascadeDeleteTiming, deleteOrphansTiming);

    public override Task Optional_many_to_one_dependents_are_orphaned_with_Added_graph(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming? cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming? deleteOrphansTiming)
        => base.Optional_many_to_one_dependents_are_orphaned_with_Added_graph(cascadeDeleteTiming, deleteOrphansTiming);

    public override Task Optional_many_to_one_dependents_with_alternate_key_are_orphaned(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => base.Optional_many_to_one_dependents_with_alternate_key_are_orphaned(cascadeDeleteTiming, deleteOrphansTiming);

    // Fails: Query translates natively but returns different data than the expected result EF-X600
    public override Task Optional_many_to_one_dependents_with_alternate_key_are_orphaned_in_store(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => SpecFails.ThrowsAsync<global::Xunit.Sdk.TrueException>(() => base.Optional_many_to_one_dependents_with_alternate_key_are_orphaned_in_store(cascadeDeleteTiming, deleteOrphansTiming));

    public override Task Optional_many_to_one_dependents_with_alternate_key_are_orphaned_starting_detached(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => base.Optional_many_to_one_dependents_with_alternate_key_are_orphaned_starting_detached(cascadeDeleteTiming, deleteOrphansTiming);

    public override Task Optional_one_to_one_are_orphaned(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => base.Optional_one_to_one_are_orphaned(cascadeDeleteTiming, deleteOrphansTiming);

    public override Task Optional_one_to_one_are_orphaned_in_store(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => base.Optional_one_to_one_are_orphaned_in_store(cascadeDeleteTiming, deleteOrphansTiming);

    public override Task Optional_one_to_one_are_orphaned_starting_detached(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => base.Optional_one_to_one_are_orphaned_starting_detached(cascadeDeleteTiming, deleteOrphansTiming);

    // Fails: Query translates natively but returns different data than the expected result EF-X600
    public override Task Optional_one_to_one_relationships_are_one_to_one()
        => SpecFails.ThrowsAsync<global::Xunit.Sdk.ThrowsException>(() => base.Optional_one_to_one_relationships_are_one_to_one());

    // Fails: Query translates natively but returns different data than the expected result EF-X600
    public override Task Optional_one_to_one_with_AK_relationships_are_one_to_one()
        => SpecFails.ThrowsAsync<global::Xunit.Sdk.ThrowsException>(() => base.Optional_one_to_one_with_AK_relationships_are_one_to_one());

    public override Task Optional_one_to_one_with_alternate_key_are_orphaned(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => base.Optional_one_to_one_with_alternate_key_are_orphaned(cascadeDeleteTiming, deleteOrphansTiming);

    public override Task Optional_one_to_one_with_alternate_key_are_orphaned_in_store(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => base.Optional_one_to_one_with_alternate_key_are_orphaned_in_store(cascadeDeleteTiming, deleteOrphansTiming);

    public override Task Optional_one_to_one_with_alternate_key_are_orphaned_starting_detached(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => base.Optional_one_to_one_with_alternate_key_are_orphaned_starting_detached(cascadeDeleteTiming, deleteOrphansTiming);

    public override Task Reparent_one_to_many_overlapping(global::Microsoft.EntityFrameworkCore.ProxyGraphUpdatesTestBase<global::MongoDB.EntityFrameworkCore.SpecificationTests.Tracking.ProxyGraphUpdatesMongoTest.ProxyGraphUpdatesMongoFixture>.ChangeMechanism changeMechanism, bool useExistingParent)
        => base.Reparent_one_to_many_overlapping(changeMechanism, useExistingParent);

    public override Task Reparent_optional_one_to_one(global::Microsoft.EntityFrameworkCore.ProxyGraphUpdatesTestBase<global::MongoDB.EntityFrameworkCore.SpecificationTests.Tracking.ProxyGraphUpdatesMongoTest.ProxyGraphUpdatesMongoFixture>.ChangeMechanism changeMechanism, bool useExistingRoot)
        => base.Reparent_optional_one_to_one(changeMechanism, useExistingRoot);

    public override Task Reparent_optional_one_to_one_with_alternate_key(global::Microsoft.EntityFrameworkCore.ProxyGraphUpdatesTestBase<global::MongoDB.EntityFrameworkCore.SpecificationTests.Tracking.ProxyGraphUpdatesMongoTest.ProxyGraphUpdatesMongoFixture>.ChangeMechanism changeMechanism, bool useExistingRoot)
        => base.Reparent_optional_one_to_one_with_alternate_key(changeMechanism, useExistingRoot);

    public override Task Reparent_required_non_PK_one_to_one(global::Microsoft.EntityFrameworkCore.ProxyGraphUpdatesTestBase<global::MongoDB.EntityFrameworkCore.SpecificationTests.Tracking.ProxyGraphUpdatesMongoTest.ProxyGraphUpdatesMongoFixture>.ChangeMechanism changeMechanism, bool useExistingRoot)
        => base.Reparent_required_non_PK_one_to_one(changeMechanism, useExistingRoot);

    public override Task Reparent_required_non_PK_one_to_one_with_alternate_key(global::Microsoft.EntityFrameworkCore.ProxyGraphUpdatesTestBase<global::MongoDB.EntityFrameworkCore.SpecificationTests.Tracking.ProxyGraphUpdatesMongoTest.ProxyGraphUpdatesMongoFixture>.ChangeMechanism changeMechanism, bool useExistingRoot)
        => base.Reparent_required_non_PK_one_to_one_with_alternate_key(changeMechanism, useExistingRoot);

    public override Task Reparent_required_one_to_one(global::Microsoft.EntityFrameworkCore.ProxyGraphUpdatesTestBase<global::MongoDB.EntityFrameworkCore.SpecificationTests.Tracking.ProxyGraphUpdatesMongoTest.ProxyGraphUpdatesMongoFixture>.ChangeMechanism changeMechanism, bool useExistingRoot)
        => base.Reparent_required_one_to_one(changeMechanism, useExistingRoot);

    public override Task Reparent_required_one_to_one_with_alternate_key(global::Microsoft.EntityFrameworkCore.ProxyGraphUpdatesTestBase<global::MongoDB.EntityFrameworkCore.SpecificationTests.Tracking.ProxyGraphUpdatesMongoTest.ProxyGraphUpdatesMongoFixture>.ChangeMechanism changeMechanism, bool useExistingRoot)
        => base.Reparent_required_one_to_one_with_alternate_key(changeMechanism, useExistingRoot);

    public override Task Reparent_to_different_one_to_many(global::Microsoft.EntityFrameworkCore.ProxyGraphUpdatesTestBase<global::MongoDB.EntityFrameworkCore.SpecificationTests.Tracking.ProxyGraphUpdatesMongoTest.ProxyGraphUpdatesMongoFixture>.ChangeMechanism changeMechanism, bool useExistingParent)
        => base.Reparent_to_different_one_to_many(changeMechanism, useExistingParent);

    public override Task Required_many_to_one_dependents_are_cascade_deleted(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => base.Required_many_to_one_dependents_are_cascade_deleted(cascadeDeleteTiming, deleteOrphansTiming);

#if EF10
    // Fails: Query translates natively but returns different data than the expected result EF-X600
    public override Task Required_many_to_one_dependents_are_cascade_deleted_in_store(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => SpecFails.ThrowsAsync<global::Xunit.Sdk.EmptyException>(() => base.Required_many_to_one_dependents_are_cascade_deleted_in_store(cascadeDeleteTiming, deleteOrphansTiming));
#else
    // Fails: Query translates natively but returns different data than the expected result EF-X600
    public override Task Required_many_to_one_dependents_are_cascade_deleted_in_store(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => SpecFails.ThrowsAsync<global::Xunit.Sdk.EmptyException>(() => base.Required_many_to_one_dependents_are_cascade_deleted_in_store(cascadeDeleteTiming, deleteOrphansTiming));
#endif

    public override Task Required_many_to_one_dependents_are_cascade_deleted_starting_detached(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => base.Required_many_to_one_dependents_are_cascade_deleted_starting_detached(cascadeDeleteTiming, deleteOrphansTiming);

    public override Task Required_many_to_one_dependents_are_cascade_detached_when_Added(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => base.Required_many_to_one_dependents_are_cascade_detached_when_Added(cascadeDeleteTiming, deleteOrphansTiming);

    public override Task Required_many_to_one_dependents_with_alternate_key_are_cascade_deleted(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => base.Required_many_to_one_dependents_with_alternate_key_are_cascade_deleted(cascadeDeleteTiming, deleteOrphansTiming);

#if EF10
    // Fails: Query translates natively but returns different data than the expected result EF-X600
    public override Task Required_many_to_one_dependents_with_alternate_key_are_cascade_deleted_in_store(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => SpecFails.ThrowsAsync<global::Xunit.Sdk.EmptyException>(() => base.Required_many_to_one_dependents_with_alternate_key_are_cascade_deleted_in_store(cascadeDeleteTiming, deleteOrphansTiming));
#else
    // Fails: Query translates natively but returns different data than the expected result EF-X600
    public override Task Required_many_to_one_dependents_with_alternate_key_are_cascade_deleted_in_store(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => SpecFails.ThrowsAsync<global::Xunit.Sdk.EmptyException>(() => base.Required_many_to_one_dependents_with_alternate_key_are_cascade_deleted_in_store(cascadeDeleteTiming, deleteOrphansTiming));
#endif

    public override Task Required_many_to_one_dependents_with_alternate_key_are_cascade_deleted_starting_detached(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => base.Required_many_to_one_dependents_with_alternate_key_are_cascade_deleted_starting_detached(cascadeDeleteTiming, deleteOrphansTiming);

    public override Task Required_many_to_one_dependents_with_alternate_key_are_cascade_detached_when_Added(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => base.Required_many_to_one_dependents_with_alternate_key_are_cascade_detached_when_Added(cascadeDeleteTiming, deleteOrphansTiming);

    public override Task Required_non_PK_one_to_one_are_cascade_deleted(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => base.Required_non_PK_one_to_one_are_cascade_deleted(cascadeDeleteTiming, deleteOrphansTiming);

    public override Task Required_non_PK_one_to_one_are_cascade_deleted_in_store(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => base.Required_non_PK_one_to_one_are_cascade_deleted_in_store(cascadeDeleteTiming, deleteOrphansTiming);

    public override Task Required_non_PK_one_to_one_are_cascade_deleted_starting_detached(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => base.Required_non_PK_one_to_one_are_cascade_deleted_starting_detached(cascadeDeleteTiming, deleteOrphansTiming);

    // Fails: Other unexpected exception from query execution EF-X605
    public override Task Required_non_PK_one_to_one_are_cascade_detached_when_Added(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => SpecFails.AsyncSomeRows<global::Xunit.Sdk.EmptyException>(() => base.Required_non_PK_one_to_one_are_cascade_detached_when_Added(cascadeDeleteTiming, deleteOrphansTiming), string.Empty);

    public override Task Required_non_PK_one_to_one_with_alternate_key_are_cascade_deleted(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => base.Required_non_PK_one_to_one_with_alternate_key_are_cascade_deleted(cascadeDeleteTiming, deleteOrphansTiming);

    public override Task Required_non_PK_one_to_one_with_alternate_key_are_cascade_deleted_in_store(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => base.Required_non_PK_one_to_one_with_alternate_key_are_cascade_deleted_in_store(cascadeDeleteTiming, deleteOrphansTiming);

    public override Task Required_non_PK_one_to_one_with_alternate_key_are_cascade_deleted_starting_detached(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => base.Required_non_PK_one_to_one_with_alternate_key_are_cascade_deleted_starting_detached(cascadeDeleteTiming, deleteOrphansTiming);

    // Fails: Other unexpected exception from query execution EF-X605
    public override Task Required_non_PK_one_to_one_with_alternate_key_are_cascade_detached_when_Added(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => SpecFails.AsyncSomeRows<global::Xunit.Sdk.EmptyException>(() => base.Required_non_PK_one_to_one_with_alternate_key_are_cascade_detached_when_Added(cascadeDeleteTiming, deleteOrphansTiming), string.Empty);

    public override Task Required_one_to_one_are_cascade_deleted(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => base.Required_one_to_one_are_cascade_deleted(cascadeDeleteTiming, deleteOrphansTiming);

    public override Task Required_one_to_one_are_cascade_deleted_in_store(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => base.Required_one_to_one_are_cascade_deleted_in_store(cascadeDeleteTiming, deleteOrphansTiming);

    public override Task Required_one_to_one_are_cascade_deleted_starting_detached(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => base.Required_one_to_one_are_cascade_deleted_starting_detached(cascadeDeleteTiming, deleteOrphansTiming);

    // Fails: Other unexpected exception from query execution EF-X605
    public override Task Required_one_to_one_are_cascade_detached_when_Added(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => SpecFails.AsyncSomeRows<global::Xunit.Sdk.EmptyException>(() => base.Required_one_to_one_are_cascade_detached_when_Added(cascadeDeleteTiming, deleteOrphansTiming), string.Empty);

    // Fails: Query translates natively but returns different data than the expected result EF-X600
    public override Task Required_one_to_one_relationships_are_one_to_one()
        => SpecFails.ThrowsAsync<global::Xunit.Sdk.ThrowsException>(() => base.Required_one_to_one_relationships_are_one_to_one());

    // Fails: Query translates natively but returns different data than the expected result EF-X600
    public override Task Required_one_to_one_with_AK_relationships_are_one_to_one()
        => SpecFails.ThrowsAsync<global::Xunit.Sdk.ThrowsException>(() => base.Required_one_to_one_with_AK_relationships_are_one_to_one());

    public override Task Required_one_to_one_with_alternate_key_are_cascade_deleted(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => base.Required_one_to_one_with_alternate_key_are_cascade_deleted(cascadeDeleteTiming, deleteOrphansTiming);

    // Fails: Other unexpected exception from query execution EF-X605
    public override Task Required_one_to_one_with_alternate_key_are_cascade_deleted_in_store(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => SpecFails.AsyncSomeRows<global::Xunit.Sdk.EmptyException>(() => base.Required_one_to_one_with_alternate_key_are_cascade_deleted_in_store(cascadeDeleteTiming, deleteOrphansTiming), string.Empty);

    public override Task Required_one_to_one_with_alternate_key_are_cascade_deleted_starting_detached(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => base.Required_one_to_one_with_alternate_key_are_cascade_deleted_starting_detached(cascadeDeleteTiming, deleteOrphansTiming);

    // Fails: Other unexpected exception from query execution EF-X605
    public override Task Required_one_to_one_with_alternate_key_are_cascade_detached_when_Added(global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming cascadeDeleteTiming, global::Microsoft.EntityFrameworkCore.ChangeTracking.CascadeTiming deleteOrphansTiming)
        => SpecFails.AsyncSomeRows<global::Xunit.Sdk.EmptyException>(() => base.Required_one_to_one_with_alternate_key_are_cascade_detached_when_Added(cascadeDeleteTiming, deleteOrphansTiming), string.Empty);

    public override Task Save_changed_optional_one_to_one(global::Microsoft.EntityFrameworkCore.ProxyGraphUpdatesTestBase<global::MongoDB.EntityFrameworkCore.SpecificationTests.Tracking.ProxyGraphUpdatesMongoTest.ProxyGraphUpdatesMongoFixture>.ChangeMechanism changeMechanism, bool useExistingEntities)
        => base.Save_changed_optional_one_to_one(changeMechanism, useExistingEntities);

    public override Task Save_changed_optional_one_to_one_with_alternate_key(global::Microsoft.EntityFrameworkCore.ProxyGraphUpdatesTestBase<global::MongoDB.EntityFrameworkCore.SpecificationTests.Tracking.ProxyGraphUpdatesMongoTest.ProxyGraphUpdatesMongoFixture>.ChangeMechanism changeMechanism, bool useExistingEntities)
        => base.Save_changed_optional_one_to_one_with_alternate_key(changeMechanism, useExistingEntities);

    // Fails: System.InvalidOperationException : The LINQ expression 'DbSet<Root>() EF-X901
    public override Task Save_changed_optional_one_to_one_with_alternate_key_in_store()
        => SpecFails.ThrowsAsync(() => base.Save_changed_optional_one_to_one_with_alternate_key_in_store());

    public override Task Save_optional_many_to_one_dependents(global::Microsoft.EntityFrameworkCore.ProxyGraphUpdatesTestBase<global::MongoDB.EntityFrameworkCore.SpecificationTests.Tracking.ProxyGraphUpdatesMongoTest.ProxyGraphUpdatesMongoFixture>.ChangeMechanism changeMechanism, bool useExistingEntities)
        => base.Save_optional_many_to_one_dependents(changeMechanism, useExistingEntities);

    public override Task Save_optional_many_to_one_dependents_with_alternate_key(global::Microsoft.EntityFrameworkCore.ProxyGraphUpdatesTestBase<global::MongoDB.EntityFrameworkCore.SpecificationTests.Tracking.ProxyGraphUpdatesMongoTest.ProxyGraphUpdatesMongoFixture>.ChangeMechanism changeMechanism, bool useExistingEntities)
        => base.Save_optional_many_to_one_dependents_with_alternate_key(changeMechanism, useExistingEntities);

    public override Task Save_removed_optional_many_to_one_dependents(global::Microsoft.EntityFrameworkCore.ProxyGraphUpdatesTestBase<global::MongoDB.EntityFrameworkCore.SpecificationTests.Tracking.ProxyGraphUpdatesMongoTest.ProxyGraphUpdatesMongoFixture>.ChangeMechanism changeMechanism)
        => base.Save_removed_optional_many_to_one_dependents(changeMechanism);

    public override Task Save_removed_optional_many_to_one_dependents_with_alternate_key(global::Microsoft.EntityFrameworkCore.ProxyGraphUpdatesTestBase<global::MongoDB.EntityFrameworkCore.SpecificationTests.Tracking.ProxyGraphUpdatesMongoTest.ProxyGraphUpdatesMongoFixture>.ChangeMechanism changeMechanism)
        => base.Save_removed_optional_many_to_one_dependents_with_alternate_key(changeMechanism);

    public override Task Save_removed_required_many_to_one_dependents(global::Microsoft.EntityFrameworkCore.ProxyGraphUpdatesTestBase<global::MongoDB.EntityFrameworkCore.SpecificationTests.Tracking.ProxyGraphUpdatesMongoTest.ProxyGraphUpdatesMongoFixture>.ChangeMechanism changeMechanism)
        => base.Save_removed_required_many_to_one_dependents(changeMechanism);

    public override Task Save_removed_required_many_to_one_dependents_with_alternate_key(global::Microsoft.EntityFrameworkCore.ProxyGraphUpdatesTestBase<global::MongoDB.EntityFrameworkCore.SpecificationTests.Tracking.ProxyGraphUpdatesMongoTest.ProxyGraphUpdatesMongoFixture>.ChangeMechanism changeMechanism)
        => base.Save_removed_required_many_to_one_dependents_with_alternate_key(changeMechanism);

    public override Task Save_required_many_to_one_dependents(global::Microsoft.EntityFrameworkCore.ProxyGraphUpdatesTestBase<global::MongoDB.EntityFrameworkCore.SpecificationTests.Tracking.ProxyGraphUpdatesMongoTest.ProxyGraphUpdatesMongoFixture>.ChangeMechanism changeMechanism, bool useExistingEntities)
        => base.Save_required_many_to_one_dependents(changeMechanism, useExistingEntities);

    public override Task Save_required_many_to_one_dependents_with_alternate_key(global::Microsoft.EntityFrameworkCore.ProxyGraphUpdatesTestBase<global::MongoDB.EntityFrameworkCore.SpecificationTests.Tracking.ProxyGraphUpdatesMongoTest.ProxyGraphUpdatesMongoFixture>.ChangeMechanism changeMechanism, bool useExistingEntities)
        => base.Save_required_many_to_one_dependents_with_alternate_key(changeMechanism, useExistingEntities);

    public override Task Save_required_non_PK_one_to_one_changed_by_reference(global::Microsoft.EntityFrameworkCore.ProxyGraphUpdatesTestBase<global::MongoDB.EntityFrameworkCore.SpecificationTests.Tracking.ProxyGraphUpdatesMongoTest.ProxyGraphUpdatesMongoFixture>.ChangeMechanism changeMechanism, bool useExistingEntities)
        => base.Save_required_non_PK_one_to_one_changed_by_reference(changeMechanism, useExistingEntities);

    public override Task Save_required_non_PK_one_to_one_changed_by_reference_with_alternate_key(global::Microsoft.EntityFrameworkCore.ProxyGraphUpdatesTestBase<global::MongoDB.EntityFrameworkCore.SpecificationTests.Tracking.ProxyGraphUpdatesMongoTest.ProxyGraphUpdatesMongoFixture>.ChangeMechanism changeMechanism, bool useExistingEntities)
        => base.Save_required_non_PK_one_to_one_changed_by_reference_with_alternate_key(changeMechanism, useExistingEntities);

    public override Task Save_required_one_to_one_changed_by_reference(global::Microsoft.EntityFrameworkCore.ProxyGraphUpdatesTestBase<global::MongoDB.EntityFrameworkCore.SpecificationTests.Tracking.ProxyGraphUpdatesMongoTest.ProxyGraphUpdatesMongoFixture>.ChangeMechanism changeMechanism)
        => base.Save_required_one_to_one_changed_by_reference(changeMechanism);

    public override Task Save_required_one_to_one_changed_by_reference_with_alternate_key(global::Microsoft.EntityFrameworkCore.ProxyGraphUpdatesTestBase<global::MongoDB.EntityFrameworkCore.SpecificationTests.Tracking.ProxyGraphUpdatesMongoTest.ProxyGraphUpdatesMongoFixture>.ChangeMechanism changeMechanism, bool useExistingEntities)
        => base.Save_required_one_to_one_changed_by_reference_with_alternate_key(changeMechanism, useExistingEntities);

    // Fails: Query translates natively but returns different data than the expected result EF-X600
    public override Task Save_two_entity_cycle_with_lazy_loading()
        => SpecFails.ThrowsAsync<global::Xunit.Sdk.ThrowsException>(() => base.Save_two_entity_cycle_with_lazy_loading());

    public override Task Sever_optional_one_to_one(global::Microsoft.EntityFrameworkCore.ProxyGraphUpdatesTestBase<global::MongoDB.EntityFrameworkCore.SpecificationTests.Tracking.ProxyGraphUpdatesMongoTest.ProxyGraphUpdatesMongoFixture>.ChangeMechanism changeMechanism)
        => base.Sever_optional_one_to_one(changeMechanism);

    public override Task Sever_optional_one_to_one_with_alternate_key(global::Microsoft.EntityFrameworkCore.ProxyGraphUpdatesTestBase<global::MongoDB.EntityFrameworkCore.SpecificationTests.Tracking.ProxyGraphUpdatesMongoTest.ProxyGraphUpdatesMongoFixture>.ChangeMechanism changeMechanism)
        => base.Sever_optional_one_to_one_with_alternate_key(changeMechanism);

    public override Task Sever_required_non_PK_one_to_one(global::Microsoft.EntityFrameworkCore.ProxyGraphUpdatesTestBase<global::MongoDB.EntityFrameworkCore.SpecificationTests.Tracking.ProxyGraphUpdatesMongoTest.ProxyGraphUpdatesMongoFixture>.ChangeMechanism changeMechanism)
        => base.Sever_required_non_PK_one_to_one(changeMechanism);

    public override Task Sever_required_non_PK_one_to_one_with_alternate_key(global::Microsoft.EntityFrameworkCore.ProxyGraphUpdatesTestBase<global::MongoDB.EntityFrameworkCore.SpecificationTests.Tracking.ProxyGraphUpdatesMongoTest.ProxyGraphUpdatesMongoFixture>.ChangeMechanism changeMechanism)
        => base.Sever_required_non_PK_one_to_one_with_alternate_key(changeMechanism);

    public override Task Sever_required_one_to_one(global::Microsoft.EntityFrameworkCore.ProxyGraphUpdatesTestBase<global::MongoDB.EntityFrameworkCore.SpecificationTests.Tracking.ProxyGraphUpdatesMongoTest.ProxyGraphUpdatesMongoFixture>.ChangeMechanism changeMechanism)
        => base.Sever_required_one_to_one(changeMechanism);

    public override Task Sever_required_one_to_one_with_alternate_key(global::Microsoft.EntityFrameworkCore.ProxyGraphUpdatesTestBase<global::MongoDB.EntityFrameworkCore.SpecificationTests.Tracking.ProxyGraphUpdatesMongoTest.ProxyGraphUpdatesMongoFixture>.ChangeMechanism changeMechanism)
        => base.Sever_required_one_to_one_with_alternate_key(changeMechanism);

    public override Task Sometimes_not_calling_DetectChanges_when_required_does_not_throw_for_null_ref()
        => base.Sometimes_not_calling_DetectChanges_when_required_does_not_throw_for_null_ref();
}
