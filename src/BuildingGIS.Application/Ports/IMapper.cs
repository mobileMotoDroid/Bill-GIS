namespace BuildingGIS.Application.Ports;

/// <summary>Maps an upstream (kikan) record to a normalized upsert row.</summary>
public interface IRecordMapper
{
    UpsertRow? Map(KikanRecord record);
}
