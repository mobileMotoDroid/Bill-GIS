using BuildingGIS.Domain.Common;

namespace BuildingGIS.Domain.Entities;

public enum PartyKind { Customer, Supplier, Contractor }
public enum FacilityKind { Office, Factory, Warehouse }
public enum EstimateStatus { Draft, Approved }
public enum OrderStatus { Ordered, PartiallyDelivered, Delivered, Cancelled }
public enum InvoiceStatus { Issued, PartiallyPaid, Paid, Overdue }
public enum DrawingStatus { Draft, InProgress, Submitted, Approved, Superseded }
public enum ProgressStatus { NotStarted, InProgress, Delayed, Completed }

public sealed record Building
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public string? AddressRaw { get; init; }
    public string? AddressNormalized { get; init; }
    public GeoPoint? Location { get; init; }
    public AccuracyLevel Accuracy { get; init; }
    public int? BuiltYear { get; init; }
    public int? Floors { get; init; }
    public string? UseType { get; init; }
    public required string SourceSystem { get; init; }
    public required string SourceId { get; init; }
    public long RowVersion { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
    public DateTimeOffset? VerifiedAt { get; init; }
}

public sealed record Project
{
    public required Guid Id { get; init; }
    public required string BranchId { get; init; }
    public required string Code { get; init; }
    public required string Name { get; init; }
    public required string Status { get; init; }
    public DateOnly? StartDate { get; init; }
    public DateOnly? EndDate { get; init; }
    public string? Assignee { get; init; }
    public string? CustomerSourceId { get; init; }
    public required string SourceSystem { get; init; }
    public required string SourceId { get; init; }
    public long RowVersion { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record ProjectBuilding
{
    public required Guid ProjectId { get; init; }
    public required Guid BuildingId { get; init; }
    public double? AllocationRatio { get; init; }
}

public sealed record Party
{
    public required Guid Id { get; init; }
    public required PartyKind Kind { get; init; }
    public required string BranchId { get; init; }
    public required string Name { get; init; }
    public GeoPoint? Location { get; init; }
    public required string SourceSystem { get; init; }
    public required string SourceId { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record Facility
{
    public required Guid Id { get; init; }
    public required FacilityKind Kind { get; init; }
    public required string BranchId { get; init; }
    public required string Name { get; init; }
    public GeoPoint? Location { get; init; }
    public long? Capacity { get; init; }
    public required string SourceSystem { get; init; }
    public required string SourceId { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record Estimate
{
    public required Guid Id { get; init; }
    public required Guid ProjectId { get; init; }
    public required int Revision { get; init; }
    public required EstimateStatus Status { get; init; }
    public long? AmountYen { get; init; }
    public long? CostYen { get; init; }
    public DateTimeOffset? ApprovedAt { get; init; }
    public required string SourceSystem { get; init; }
    public required string SourceId { get; init; }
}

public sealed record Drawing
{
    public required Guid Id { get; init; }
    public required Guid ProjectId { get; init; }
    public required int Revision { get; init; }
    public string? FileRef { get; init; }
    public required DrawingStatus ApprovalStatus { get; init; }
    public string? Checksum { get; init; }
    public required string SourceSystem { get; init; }
    public required string SourceId { get; init; }
}

public sealed record SalesOrder
{
    public required Guid Id { get; init; }
    public required Guid ProjectId { get; init; }
    public required string LineKey { get; init; }
    public long? AmountYen { get; init; }
    public required OrderStatus Status { get; init; }
    public DateOnly? DueDate { get; init; }
    public Guid? CounterpartyId { get; init; }
    public required string SourceSystem { get; init; }
    public required string SourceId { get; init; }
}

public sealed record Invoice
{
    public required Guid Id { get; init; }
    public required Guid CustomerId { get; init; }
    public Guid? ProjectId { get; init; }
    public required DateOnly IssuedOn { get; init; }
    public required DateOnly DueOn { get; init; }
    public required long AmountYen { get; init; }
    public required InvoiceStatus Status { get; init; }
    public required string SourceSystem { get; init; }
    public required string SourceId { get; init; }
}

public sealed record Payment
{
    public required Guid Id { get; init; }
    public required DateOnly ReceivedOn { get; init; }
    public required long AmountYen { get; init; }
    public required string SourceSystem { get; init; }
    public required string SourceId { get; init; }
}

public sealed record PaymentAllocation
{
    public required Guid InvoiceId { get; init; }
    public required Guid PaymentId { get; init; }
    public required long AmountYen { get; init; }
}

public sealed record SalesRecord
{
    public required Guid Id { get; init; }
    public required Guid ProjectId { get; init; }
    public required DateOnly AccountingDate { get; init; }
    public required long AmountYen { get; init; }
    public long? CostYen { get; init; }
    public Guid? ReversalOf { get; init; }
    public required string SourceSystem { get; init; }
    public required string SourceId { get; init; }
}

public sealed record ConstructionProgress
{
    public required Guid Id { get; init; }
    public required Guid ProjectId { get; init; }
    public required ProgressStatus Status { get; init; }
    public required DateTimeOffset EventTime { get; init; }
    public int? ProgressPercent { get; init; }
    public required string SourceSystem { get; init; }
    public required string SourceId { get; init; }
}

public sealed record SalesArea
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public string? Assignee { get; init; }
    public string? PolygonWkt { get; init; }
    public long RowVersion { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record SavedView
{
    public required Guid Id { get; init; }
    public required string OwnerId { get; init; }
    public required string FilterJson { get; init; }
    public long RowVersion { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record AuditEvent
{
    public required Guid Id { get; init; }
    public required string Actor { get; init; }
    public required string Action { get; init; }
    public string? ResourceId { get; init; }
    public string? Scope { get; init; }
    public required string Result { get; init; }
    public required string CorrelationId { get; init; }
    public required DateTimeOffset EventAt { get; init; }
}

public sealed record EditHistoryEntry
{
    public required Guid Id { get; init; }
    public required string ResourceType { get; init; }
    public required string ResourceId { get; init; }
    public required string Actor { get; init; }
    public required string Action { get; init; }
    public string? DetailJson { get; init; }
    public required DateTimeOffset EventAt { get; init; }
}

public sealed record LocalUser
{
    public required string Sid { get; init; }
    public required string DisplayName { get; init; }
    public required IReadOnlyList<string> Roles { get; init; }
    public required IReadOnlyList<string> Scopes { get; init; }
    public required IReadOnlyList<string> BranchIds { get; init; }
}
