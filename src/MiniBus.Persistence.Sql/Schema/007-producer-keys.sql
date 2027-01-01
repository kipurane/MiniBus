IF OBJECT_ID(N'MiniBus.ProducerKeys', N'U') IS NULL
BEGIN
    CREATE TABLE MiniBus.ProducerKeys
    (
        ScopeHash binary(32) NOT NULL PRIMARY KEY,
        RequestHash binary(32) NOT NULL,
        OutgoingMessageId nvarchar(200) NOT NULL,
        ExpiresUtc datetime2(7) NOT NULL
    );

    CREATE INDEX IX_ProducerKeys_ExpiresUtc ON MiniBus.ProducerKeys (ExpiresUtc);
END;
