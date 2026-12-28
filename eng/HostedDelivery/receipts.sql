CREATE TABLE dbo.BenchmarkReceipts (
    ReceiptId bigint IDENTITY PRIMARY KEY,
    RunId uniqueidentifier NOT NULL,
    Item int NOT NULL,
    Applied bit NOT NULL,
    Instance nvarchar(256) NOT NULL,
    TransactionMs float NOT NULL,
    SlotWaitMs float NOT NULL,
    OpenMs float NOT NULL,
    INDEX IX_BenchmarkRun (RunId)
);
