namespace BuildingGIS.Domain.Common;

public sealed record Error(ErrorCode Code, string CorrelationId, bool Retryable, string SafeMessage);
