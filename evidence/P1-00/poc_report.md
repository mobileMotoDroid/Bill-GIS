# P1-00 PoC 実行証跡

- commit: 6eb7d2fae929e33303c38b9723006b0d2e0ce492
- OS: Windows 11 x64 (10.0.26300)
- SDK: 10.0.402
- runtime: win-x64
- datetime: 2026-11-30T22:12:04Z
- packages: Microsoft.Data.Sqlite 10.x / mod_spatialite 4.3.0.1 (NuGet, runtimes/win-x64/native 同梱)
- command: dotnet run -c Release (tools/BuildingGIS.Poc)

## 結果
DB: C:\Users\Moto\AppData\Local\Temp\bgis_poc_3b0b2144\poc.db
OS: Microsoft Windows 10.0.26300 / X64
[PASS] mod_spatialite native dir located C:\Users\Moto\Documents\Projects\Bill-GIS\tools\BuildingGIS.Poc\bin\Release\net10.0\runtimes\win-x64\native
[PASS] mod_spatialite.dll exists C:\Users\Moto\Documents\Projects\Bill-GIS\tools\BuildingGIS.Poc\bin\Release\net10.0\runtimes\win-x64\native\mod_spatialite.dll
[PASS] sqlite_version 3.53.4
[PASS] journal_mode=WAL wal
[PASS] foreign_keys=ON 1
[PASS] busy_timeout=5000 5000
[PASS] load mod_spatialite version=4.3.0a
  PROJ: Rel. 5.1.0, June 1st, 2018  GEOS: 3.6.3-CAPI-1.10.3 80c13047
[PASS] InitSpatialMetaData 
[PASS] AddGeometryColumn+CreateSpatialIndex add=1 idx=1
[PASS] insert 3 buildings 
[PASS] axis order MakePoint(lon,lat) 
[PASS] bbox+ST_Intersects (boundary included) count=2
[PASS] ST_Covers boundary count=2
[PASS] geodesic distance ~400km 399168 m
  planar(degree) distance = 398409.3596 (NOT meters - must not be used as metric)
[PASS] ST_Transform 4326->3857 x=15556386.8 y=4253746.4
[PASS] NULL location insert 
[PASS] reject invalid axis (lat=137 handled by validation, not geometry) app-layer range check required
=== PoC summary ===
ALL CHECKS PASSED
