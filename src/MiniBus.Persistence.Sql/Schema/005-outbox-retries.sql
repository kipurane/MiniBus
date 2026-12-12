IF COL_LENGTH(N'MiniBus.Outbox', N'NextAttemptUtc') IS NULL
BEGIN
    ALTER TABLE MiniBus.Outbox ADD NextAttemptUtc datetimeoffset NULL;
END;

IF COL_LENGTH(N'MiniBus.Outbox', N'QuarantinedUtc') IS NULL
BEGIN
    ALTER TABLE MiniBus.Outbox ADD QuarantinedUtc datetimeoffset NULL;
END;
