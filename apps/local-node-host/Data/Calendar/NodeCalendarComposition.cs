using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using Harborline.Blocks.Calendar.Booking;
using Harborline.Blocks.Calendar.DependencyInjection;
using Harborline.Blocks.Calendar.Services;

namespace Harborline.Api.LocalNodeHost.Data.Calendar;

/// <summary>
/// Single source of truth for the node-side CALENDAR composition (ONR app-calendar survey
/// 2026-06-24, inc-0). Registers the calendar block (<c>AddBlocksCalendar</c> — currently ZERO
/// consumers on main) and OVERRIDES its in-memory <see cref="ICalendarEventStore"/> /
/// <see cref="IResourceAvailabilityStore"/> with the durable <c>NodeEf</c> stores over the recoverable
/// <see cref="NodeLocalCalendarDbContext"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Override posture.</b> <c>AddBlocksCalendar</c> registers every calendar service with
/// <c>TryAdd</c>, so a host can pre-register a durable store to win — exactly the
/// <c>NodeEfGrantStore : IGrantStore</c> override pattern the KG slice used. This composition calls
/// <c>AddBlocksCalendar</c> first (which registers the in-memory stores via <c>TryAdd</c>) then
/// replaces the two store registrations with the <c>NodeEf</c> ones via <c>AddSingleton</c> (a later
/// non-<c>TryAdd</c> registration is the last-wins resolution EF/DI uses for the single-service
/// <c>GetRequiredService</c> the free/busy + query services resolve). The query / free-busy / booking
/// services from the block are kept as-is — they consume the (now durable) stores through the
/// interface.
/// </para>
/// <para>
/// <b>Held Booking services.</b> While ADR-0110's host-enablement hold stands (R-0181: the whole host),
/// the block's definition-backed Booking path is removed after <c>AddBlocksCalendar</c>:
/// <see cref="IBookingInterpreter"/>, <see cref="BookingAllocationWrite"/>,
/// <see cref="BookableClaimService"/> and the <see cref="ICalendarOccupancyCommit"/> registration that
/// serves them. Lifting the hold means composing the Records writer and an occupancy commit over the
/// durable event store, not deleting these removals alone.
/// </para>
/// <para>
/// The caller is responsible for having already registered
/// <c>IDbContextFactory&lt;NodeLocalCalendarDbContext&gt;</c> (via
/// <c>AddSqlCipherLocalNodeDbContext</c> / <c>...WithStoreDek</c>), so the durable stores can resolve
/// the SQLCipher-keyed context factory.
/// </para>
/// </remarks>
public static class NodeCalendarComposition
{
    /// <summary>
    /// Registers the calendar block + overrides its in-memory stores with the durable <c>NodeEf</c>
    /// stores. Idempotent in the sense that <c>AddBlocksCalendar</c> is <c>TryAdd</c>-based; the two
    /// store overrides are plain <c>AddSingleton</c> (last-wins).
    /// </summary>
    public static IServiceCollection AddNodeCalendar(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Register the block (in-memory stores via TryAdd + the query / free-busy / booking services).
        services.AddBlocksCalendar();
        // ADR-0110 / R-0181 holds the whole host; no definition store is composed until the hold lifts.
        services.RemoveAll<IBookingInterpreter>();
        // T-1353 — the same hold keeps the definition-backed allocation path (platform T-606/allocation-write,
        // platform #643) out of the host: BookingAllocationWrite writes the Allocation through the platform
        // Records writer (RecordWriteOperation), which the host does not compose while ADR-0110's hold
        // covers the whole host (R-0181 ruling, 2026-11-12). BookableClaimService exists only to drive that
        // write, and the ICalendarOccupancyCommit registration exists only to serve it (the durable
        // NodeEfCalendarEventStore does not implement it). The ordinary appointment path (IBookingService)
        // and the calendar reads need none of the three.
        services.RemoveAll<BookingAllocationWrite>();
        services.RemoveAll<BookableClaimService>();
        services.RemoveAll<ICalendarOccupancyCommit>();

        // Override the two stores with the durable NodeEf implementations over the recoverable
        // SQLCipher local-node.db. A plain AddSingleton AFTER AddBlocksCalendar is the last
        // registration, so GetRequiredService<ICalendarEventStore> / <IResourceAvailabilityStore>
        // (the way FreeBusyService + CalendarParticipantCalendarQuery consume them) resolve the
        // durable store.
        services.AddSingleton<ICalendarEventStore, NodeEfCalendarEventStore>();
        services.AddSingleton<IResourceAvailabilityStore, NodeEfResourceAvailabilityStore>();

        // C1 (calendar productization #149) — override the block's in-memory owned-calendar store with the
        // durable NodeEf one over the SAME recoverable SQLCipher local-node.db, exactly as for the event
        // store above.
        services.AddSingleton<ICalendarStore, NodeEfCalendarStore>();

        // T-568 / T-524 — the platform's BookingService (scoped) resolves the requester from the platform's
        // IPartyContext; the node answers it from its own fail-closed ADR-0102 party seam, so a booking is
        // attributed to the same server-derived Party every other node mutation is.
        services.TryAddScoped<Harborline.Foundation.Authorization.IPartyContext, NodeCalendarRequester>();

        return services;
    }
}

/// <summary>
/// The platform's <see cref="Harborline.Foundation.Authorization.IPartyContext"/> over the node's
/// <see cref="Harborline.Api.Foundation.Authorization.IPartyContext"/>: one requester resolution, and a
/// principal the node cannot resolve becomes the platform's refusal (<c>NO_REQUESTER</c> at the booking).
/// </summary>
internal sealed class NodeCalendarRequester(Harborline.Api.Foundation.Authorization.IPartyContext node)
    : Harborline.Foundation.Authorization.IPartyContext
{
    public async ValueTask<Guid> GetCurrentPartyIdAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await node.GetCurrentPartyIdAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Harborline.Api.Foundation.Authorization.PrincipalPartyResolutionException)
        {
            throw Harborline.Foundation.Authorization.PrincipalPartyResolutionException.NoAuthenticatedPrincipal();
        }
    }
}
