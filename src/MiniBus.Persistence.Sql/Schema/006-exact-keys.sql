-- Indexed binary projections preserve UTF-16 code units, including trailing spaces.
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;
SET XACT_ABORT ON;

BEGIN TRANSACTION;

IF COL_LENGTH(N'MiniBus.Inbox', N'EndpointKey') IS NULL
BEGIN
    ALTER TABLE MiniBus.Inbox ADD
        EndpointKey AS CONVERT(varbinary(400), EndpointName) PERSISTED NOT NULL,
        MessageKey AS CONVERT(varbinary(400), MessageId) PERSISTED NOT NULL;
    ALTER TABLE MiniBus.Inbox DROP CONSTRAINT PK_MiniBus_Inbox;
    EXEC(N'ALTER TABLE MiniBus.Inbox ADD CONSTRAINT PK_MiniBus_Inbox PRIMARY KEY (EndpointKey, MessageKey)');
END;

IF COL_LENGTH(N'MiniBus.Sagas', N'DataTypeKey') IS NULL
BEGIN
    ALTER TABLE MiniBus.Sagas ADD
        DataTypeKey AS CONVERT(varbinary(2048), DataType),
        CorrelationKey AS CONVERT(varbinary(400), CorrelationId);
    DROP INDEX UX_MiniBus_Sagas_DataType_CorrelationId ON MiniBus.Sagas;
    EXEC(N'CREATE UNIQUE INDEX UX_MiniBus_Sagas_DataType_CorrelationId ON MiniBus.Sagas (DataTypeKey, CorrelationKey)');
END;

COMMIT;
