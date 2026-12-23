-- Optional DBA install after migration 005. Grant EXECUTE separately.
IF COL_LENGTH(N'MiniBus.Outbox', N'RecoveryVersion') IS NULL
    ALTER TABLE MiniBus.Outbox ADD RecoveryVersion rowversion;

IF OBJECT_ID(N'MiniBus.OutboxRecovery', N'U') IS NULL
    CREATE TABLE MiniBus.OutboxRecovery
    (
        Ticket uniqueidentifier PRIMARY KEY,
        OperatorLogin sysname NOT NULL,
        PreviewUtc datetime2 NOT NULL,
        Id uniqueidentifier NOT NULL,
        RowStamp binary(8) NOT NULL,
        EndpointName nvarchar(200) NOT NULL,
        OutgoingMessageId nvarchar(200) NOT NULL,
        AttemptCount int NOT NULL,
        QuarantinedUtc datetimeoffset NOT NULL,
        Outcome varchar(12) NOT NULL,
        DecisionUtc datetime2 NULL,
        Reason nvarchar(256) NULL
    );
GO
CREATE OR ALTER PROCEDURE MiniBus.RecoverOutbox
    @Id uniqueidentifier,
    @Ticket uniqueidentifier = NULL,
    @Confirm bit = 0,
    @Reason nvarchar(max) = NULL
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;
    SET LOCK_TIMEOUT 5000;

    IF @@TRANCOUNT <> 0 OR (@@OPTIONS & 2) <> 0
        THROW 51000, 'Use an autocommit session.', 1;

    IF @Ticket IS NULL AND @Confirm = 0
    BEGIN
        SET @Ticket = NEWID();
        INSERT MiniBus.OutboxRecovery
            (Ticket, OperatorLogin, PreviewUtc, Id, RowStamp, EndpointName,
             OutgoingMessageId, AttemptCount, QuarantinedUtc, Outcome)
        SELECT @Ticket, ORIGINAL_LOGIN(), SYSUTCDATETIME(), Id, RecoveryVersion, EndpointName,
               OutgoingMessageId, AttemptCount, QuarantinedUtc, 'Preview'
        FROM MiniBus.Outbox
        WHERE Id = @Id AND QuarantinedUtc IS NOT NULL AND ClaimedUtc IS NULL
          AND DispatchedUtc IS NULL AND NextAttemptUtc IS NULL;

        IF @@ROWCOUNT <> 1
            THROW 51001, 'Operation unavailable for recovery.', 1;

        SELECT Ticket, Id, EndpointName, OutgoingMessageId, AttemptCount, QuarantinedUtc
        FROM MiniBus.OutboxRecovery WHERE Ticket = @Ticket;
        RETURN;
    END;

    IF @Ticket IS NULL OR ISNULL(@Confirm, 0) <> 1 OR DATALENGTH(@Reason) > 512
        OR NULLIF(TRIM(NCHAR(9) + NCHAR(10) + NCHAR(13) + N' ' FROM @Reason), N'') IS NULL
        THROW 51002, 'Supply a preview ticket, confirmation and reason (1-256 characters).', 1;

    BEGIN TRY
        BEGIN TRANSACTION;
        DECLARE @Stamp binary(8), @Outcome varchar(12);
        SELECT @Stamp = RowStamp FROM MiniBus.OutboxRecovery WITH (UPDLOCK)
        WHERE Ticket = @Ticket AND Id = @Id AND OperatorLogin = ORIGINAL_LOGIN()
          AND Outcome = 'Preview';

        IF @Stamp IS NULL
            THROW 51003, 'Invalid or consumed preview.', 1;

        UPDATE MiniBus.Outbox
        SET QuarantinedUtc = NULL, LastError = NULL
        WHERE Id = @Id AND RecoveryVersion = @Stamp AND QuarantinedUtc IS NOT NULL
          AND ClaimedUtc IS NULL AND DispatchedUtc IS NULL AND NextAttemptUtc IS NULL;

        SET @Outcome = CASE WHEN @@ROWCOUNT = 1 THEN 'Requeued' ELSE 'Conflict' END;
        UPDATE MiniBus.OutboxRecovery
        SET Outcome = @Outcome, DecisionUtc = SYSUTCDATETIME(), Reason = @Reason
        WHERE Ticket = @Ticket;
        IF @@ROWCOUNT <> 1
            THROW 51004, 'Cannot record recovery.', 1;
        COMMIT;
        SELECT @Outcome AS Outcome;
    END TRY
    BEGIN CATCH
        IF XACT_STATE() <> 0 ROLLBACK;
        THROW;
    END CATCH;
END;
