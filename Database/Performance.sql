USE master;
GO
IF DB_ID(N'HMERPerformance') IS NULL
    CREATE DATABASE HMERPerformance;
GO
USE HMERPerformance;
GO
IF OBJECT_ID(N'dbo.PrefabCost', N'U') IS NULL
CREATE TABLE dbo.PrefabCost (
    BuildId varchar(80) NOT NULL,
    Prefab nvarchar(180) COLLATE Latin1_General_100_BIN2 NOT NULL,
    Samples bigint NOT NULL CHECK (Samples > 0),
    MeanUs float NOT NULL CHECK (MeanUs >= 0),
    UpdatedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT PK_PrefabCost PRIMARY KEY (BuildId, Prefab)
);
GO
CREATE OR ALTER PROCEDURE dbo.SavePrefabCost
    @BuildId varchar(80), @Prefab nvarchar(180), @Count int, @MeanUs float
AS
BEGIN
    SET XACT_ABORT, NOCOUNT ON;
    BEGIN TRANSACTION;
    UPDATE dbo.PrefabCost WITH (UPDLOCK, SERIALIZABLE)
    SET MeanUs = MeanUs + (@MeanUs - MeanUs) * @Count / (Samples + @Count),
        Samples = Samples + @Count, UpdatedUtc = SYSUTCDATETIME()
    WHERE BuildId = @BuildId AND Prefab = @Prefab;
    IF @@ROWCOUNT = 0
        INSERT dbo.PrefabCost(BuildId, Prefab, Samples, MeanUs)
        VALUES (@BuildId, @Prefab, @Count, @MeanUs);
    COMMIT;
END;
GO

IF OBJECT_ID(N'dbo.SchematicCost', N'U') IS NULL
CREATE TABLE dbo.SchematicCost (
    BuildId varchar(80) NOT NULL,
    Schematic nvarchar(180) COLLATE Latin1_General_100_BIN2 NOT NULL,
    Samples bigint NOT NULL CHECK (Samples > 0),
    Blocks bigint NOT NULL,
    AutoVisuals bigint NOT NULL,
    MergedVisuals bigint NOT NULL,
    CacheHits bigint NOT NULL,
    MeanMs float NOT NULL CHECK (MeanMs >= 0),
    UpdatedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT PK_SchematicCost PRIMARY KEY (BuildId, Schematic)
);
GO
CREATE OR ALTER PROCEDURE dbo.SaveSchematicCost
    @BuildId varchar(80), @Name nvarchar(180), @Count bigint, @Blocks bigint,
    @Auto bigint, @Merged bigint, @Hits bigint, @MeanMs float
AS
BEGIN
    SET XACT_ABORT, NOCOUNT ON;
    BEGIN TRANSACTION;
    UPDATE dbo.SchematicCost WITH (UPDLOCK, SERIALIZABLE)
    SET MeanMs = MeanMs + (@MeanMs - MeanMs) * @Count / (Samples + @Count),
        Samples = Samples + @Count, Blocks = Blocks + @Blocks,
        AutoVisuals = AutoVisuals + @Auto, MergedVisuals = MergedVisuals + @Merged,
        CacheHits = CacheHits + @Hits, UpdatedUtc = SYSUTCDATETIME()
    WHERE BuildId = @BuildId AND Schematic = @Name;
    IF @@ROWCOUNT = 0
        INSERT dbo.SchematicCost(BuildId, Schematic, Samples, Blocks, AutoVisuals, MergedVisuals, CacheHits, MeanMs)
        VALUES (@BuildId, @Name, @Count, @Blocks, @Auto, @Merged, @Hits, @MeanMs);
    COMMIT;
END;
GO
