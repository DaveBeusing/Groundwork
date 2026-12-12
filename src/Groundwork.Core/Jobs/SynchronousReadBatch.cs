namespace Groundwork.Core;

public enum SynchronousReadBatchAdmission : byte { Admitted = 1, Invalid, Closed, NotReady, CapacityExceeded, Expired }
public enum SynchronousReadBatchClaim : byte { Claimed = 1, Cancelled, Invalid }
public enum SynchronousReadBatchRelease : byte { Invalid = 0, NotQuiescent, ReleasedCurrent, ReleasedCancelled }

/// <summary>An opaque, single-generation read pin. Only Core can issue a ticket.</summary>
public readonly struct SynchronousReadBatchTicket
{
    internal SynchronousReadBatchTicket(SynchronousReadBatchRegistration issuer, ulong generation)
        => (Issuer, Generation) = (issuer, generation);
    internal SynchronousReadBatchRegistration? Issuer { get; }
    public ulong Generation { get; }
    public bool IsValid => Issuer is not null && Generation != 0;
}

/// <summary>Composition-only custody bundle. A successful disposal permanently closes registration.</summary>
public sealed class SynchronousReadBatchRegistration
{
    internal SynchronousReadBatchRegistration(WorldPublicationAuthority authority, JobHandlerId first, JobHandlerId second)
    {
        Authority = authority; FirstResident = first; SecondResident = second;
        Fields.Padding = 0;
        OwnerThread = Environment.CurrentManagedThreadId;
        Owner = new(this); FirstLane = new(this, 0); SecondLane = new(this, 1);
    }
    internal readonly WorldPublicationAuthority Authority;
    internal CoreBatchFields Fields;
    internal int OwnerThread { get => Fields.OwnerThread; set => Fields.OwnerThread = value; }
    internal IRuntimeWorkLease? Retention;
    internal object? Custodian;
    internal JobId FirstJob, SecondJob;
    internal ulong SafetyGeneration;
    internal ulong Generation { get => Fields.Generation; set => Fields.Generation = value; }
    internal BarrierStamp Stamp { get => Fields.Stamp; set => Fields.Stamp = value; }
    internal Guid Cut { get => Fields.Cut; set => Fields.Cut = value; }
    internal RuntimeDeadline Deadline { get => Fields.Deadline; set => Fields.Deadline = value; }
    internal int Dispatched { get => Fields.Dispatched; set => Fields.Dispatched = value; }
    internal int Claimed { get => Fields.Claimed; set => Fields.Claimed = value; }
    internal int Completed { get => Fields.Completed; set => Fields.Completed = value; }
    internal int Settled;
    internal bool Bound { get => (Fields.Flags & 1) != 0; set => SetFlag(1, value); }
    internal bool Closed { get => (Fields.Flags & 2) != 0; set => SetFlag(2, value); }
    internal bool Active { get => (Fields.Flags & 4) != 0; set => SetFlag(4, value); }
    internal bool Disposed { get => (Fields.Flags & 8) != 0; set => SetFlag(8, value); }
    private void SetFlag(int flag, bool value) => Fields.Flags = value ? Fields.Flags | flag : Fields.Flags & ~flag;
    public JobHandlerId FirstResident { get; }
    public JobHandlerId SecondResident { get; }
    public SynchronousReadBatchOwner Owner { get; }
    public SynchronousReadBatchLane FirstLane { get; }
    public SynchronousReadBatchLane SecondLane { get; }
    public bool TryDispose() => Authority.DisposeBatch(this);
}

public sealed class SynchronousReadBatchOwner
{
    private readonly SynchronousReadBatchRegistration _registration;
    internal SynchronousReadBatchOwner(SynchronousReadBatchRegistration registration) => _registration = registration;
    public SynchronousReadBatchAdmission TryEnter(BarrierStamp stamp, Guid collisionIdentity, RuntimeDeadline deadline,
        out SynchronousReadBatchTicket ticket) => _registration.Authority.EnterBatch(_registration, stamp, collisionIdentity, deadline, out ticket);
    public bool TryBindResidents(JobId first, JobId second, object lifetimeCustodian)
        => _registration.Authority.BindBatch(_registration, first, second, lifetimeCustodian);
    public bool IsStopRequested => _registration.Authority.BatchStopped(_registration);
    public bool IsCurrent(SynchronousReadBatchTicket ticket) => _registration.Authority.CurrentBatch(_registration, ticket);
    public bool TryMarkDispatched(SynchronousReadBatchTicket ticket, int lane) => _registration.Authority.DispatchBatch(_registration, ticket, lane);
    public bool TryAbandonUndispatched(SynchronousReadBatchTicket ticket, int lane) => _registration.Authority.AbandonBatch(_registration, ticket, lane);
    public SynchronousReadBatchRelease TryRelease(SynchronousReadBatchTicket ticket) => _registration.Authority.ReleaseBatch(_registration, ticket);
    public void RequestStop() => _registration.Authority.StopBatch(_registration);
}

public sealed class SynchronousReadBatchLane
{
    private readonly SynchronousReadBatchRegistration _registration;
    private readonly int _lane;
    internal SynchronousReadBatchLane(SynchronousReadBatchRegistration registration, int lane) => (_registration, _lane) = (registration, lane);
    public SynchronousReadBatchClaim TryClaim(SynchronousReadBatchTicket ticket) => _registration.Authority.ClaimBatch(_registration, ticket, _lane);
    public bool TryComplete(SynchronousReadBatchTicket ticket) => _registration.Authority.CompleteBatch(_registration, ticket, _lane);
    public bool TryNotifyResidentSettled() => _registration.Authority.SettleBatchResident(_registration, _lane);
}

[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
internal struct CoreBatchFields
{
    internal ulong Generation;
    internal BarrierStamp Stamp;
    internal Guid Cut;
    internal RuntimeDeadline Deadline;
    internal int Dispatched, Claimed, Completed, Flags, OwnerThread, Padding;
}