using Harborline.Api.LocalNodeHost.Data.Calendar;
using Harborline.Blocks.Calendar.Booking;
using Harborline.Blocks.Calendar.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Harborline.Api.LocalNodeHost.Tests.Calendar;

public sealed class CalendarCompositionTests
{
    [Fact]
    public async Task Development_graph_validates_without_a_booking_interpreter()
    {
        await ProbeComposedGraphAsync((_, provider) =>
            Assert.Null(provider.GetService<IBookingInterpreter>()));
    }

    /// <summary>
    /// T-1353. ADR-0110's host-enablement hold covers the whole host (the owner's R-0181 ruling of
    /// 2026-11-12), so the definition-backed allocation services platform #643 added to
    /// <c>AddBlocksCalendar</c> (T-606/allocation-write) are not composed. Oracle: the four service types
    /// are named here as literals from platform #643's registration and the hold record, not read from the
    /// host's removal list; Development composition validates the graph on build.
    /// </summary>
    [Fact]
    public async Task Composed_graph_holds_the_definition_backed_allocation_services_out()
    {
        Type[] held =
        [
            typeof(IBookingInterpreter),
            typeof(BookingAllocationWrite),
            typeof(BookableClaimService),
            typeof(ICalendarOccupancyCommit),
        ];

        await ProbeComposedGraphAsync((services, provider) =>
        {
            foreach (var type in held)
                Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == type);

            using var scope = provider.CreateScope();
            foreach (var type in held)
                Assert.Null(scope.ServiceProvider.GetService(type));
        });
    }

    /// <summary>
    /// T-1353. With the allocation services held out, the existing appointment path and the calendar
    /// reads still resolve on the composed host graph, over the durable node stores. Oracle: the expected
    /// implementations are the node's durable store types named as literals (the override posture
    /// documented on <see cref="NodeCalendarComposition"/> since inc-0), and the platform booking service
    /// type is the one platform's block registers for <see cref="IBookingService"/>.
    /// </summary>
    [Fact]
    public async Task Composed_graph_still_resolves_appointments_and_calendar_reads()
    {
        await ProbeComposedGraphAsync((_, provider) =>
        {
            using var scope = provider.CreateScope();
            var services = scope.ServiceProvider;

            Assert.IsType<BookingService>(services.GetRequiredService<IBookingService>());
            Assert.IsType<NodeEfCalendarEventStore>(services.GetRequiredService<ICalendarEventStore>());
            Assert.IsType<NodeEfResourceAvailabilityStore>(services.GetRequiredService<IResourceAvailabilityStore>());
            Assert.IsType<NodeEfCalendarStore>(services.GetRequiredService<ICalendarStore>());
            Assert.NotNull(services.GetRequiredService<ICalendarParticipantCalendarQuery>());
            Assert.NotNull(services.GetRequiredService<IFreeBusyService>());
            Assert.NotNull(services.GetRequiredService<ICalendarContextQuery>());
        });
    }

    private static async Task ProbeComposedGraphAsync(Action<IServiceCollection, IServiceProvider> probe)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"calendar-composition-{Guid.NewGuid():N}");
        IServiceProvider? provider = null;
        try
        {
            await Assert.ThrowsAsync<CompositionProbeCompleteException>(() =>
                global::LocalNodeHostComposition.RunAsync(
                    ["--environment=Development", "--LocalNode:RootSeedHex=" + new string('7', 64),
                     "--LocalNode:Diagnostics:CommsDiagnosticLogging=false", "--Logging:EventLog:LogLevel:Default=None"],
                    sessionTokenOverride: "calendar-composition-probe", dataDirectory: directory,
                    installFootprintRootOverride: directory,
                    finalServiceProviderProbe: (services, factory) =>
                    {
                        provider = factory.CreateServiceProvider(factory.CreateBuilder(services));
                        probe(services, provider);
                        throw new CompositionProbeCompleteException();
                    }));
        }
        finally
        {
            if (provider is IAsyncDisposable asyncDisposable) await asyncDisposable.DisposeAsync();
            else if (provider is IDisposable disposable) disposable.Dispose();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class CompositionProbeCompleteException : Exception;
}
