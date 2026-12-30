CREATE TABLE [dbo].[InventoryReservations]
(
    InvoiceId nvarchar(200) NOT NULL,
    InvoiceKey AS CONVERT(varbinary(400), InvoiceId) PERSISTED NOT NULL,
    InvoiceByteLength AS DATALENGTH(InvoiceId) PERSISTED NOT NULL,
    CustomerId nvarchar(200) NOT NULL,
    Sku nvarchar(200) NOT NULL,
    Quantity int NOT NULL,
    PRIMARY KEY (InvoiceKey, InvoiceByteLength)
);
