
CREATE TABLE dbo.{{PREFIX}}payment_orders (
 OrderId NVARCHAR(160) NOT NULL PRIMARY KEY, PlayerId NVARCHAR(160) NOT NULL, RequestKey NVARCHAR(160) NOT NULL,
 SnapshotJson NVARCHAR(MAX) NOT NULL, SnapshotMac NVARCHAR(160) NOT NULL, KeyId NVARCHAR(160) NOT NULL,
 Status NVARCHAR(160) NOT NULL, CreatedAtUtc NVARCHAR(160) NOT NULL, ExpiresAtUtc NVARCHAR(160) NOT NULL,
 ReportedAtUtc NVARCHAR(160) NULL, ApprovedAtUtc NVARCHAR(160) NULL, ReceiptId NVARCHAR(160) NULL,
 LedgerTransactionId NVARCHAR(160) NULL, BankReference NVARCHAR(160) NULL,
 ReviewedBy NVARCHAR(160) NULL, ReviewReason NVARCHAR(500) NULL, ApprovalMac NVARCHAR(160) NULL, LedgerEntryHash NVARCHAR(64) NULL,
 PlayerReadAtUtc NVARCHAR(160) NOT NULL, AdminReadAtUtc NVARCHAR(160) NOT NULL, UNIQUE(PlayerId, RequestKey)
);
CREATE INDEX IX_{{PREFIX}}payment_player ON dbo.{{PREFIX}}payment_orders(PlayerId, CreatedAtUtc);
CREATE INDEX IX_{{PREFIX}}payment_status ON dbo.{{PREFIX}}payment_orders(Status, CreatedAtUtc);
CREATE TABLE dbo.{{PREFIX}}payment_messages (
 Id NVARCHAR(160) NOT NULL PRIMARY KEY, OrderId NVARCHAR(160) NOT NULL REFERENCES dbo.{{PREFIX}}payment_orders(OrderId),
 SenderRole NVARCHAR(160) NOT NULL, MessageText NVARCHAR(2000) NOT NULL, CreatedAtUtc NVARCHAR(160) NOT NULL,
 RequestKey NVARCHAR(160) NOT NULL, UNIQUE(OrderId, SenderRole, RequestKey)
);
CREATE INDEX IX_{{PREFIX}}payment_messages_order ON dbo.{{PREFIX}}payment_messages(OrderId, CreatedAtUtc, Id);
CREATE TABLE dbo.{{PREFIX}}payment_mail (
 OrderId NVARCHAR(160) NOT NULL PRIMARY KEY REFERENCES dbo.{{PREFIX}}payment_orders(OrderId),
 Status NVARCHAR(160) NOT NULL, Attempts INT NOT NULL DEFAULT 0, AvailableAtUtc NVARCHAR(160) NOT NULL,
 Lease NVARCHAR(160) NULL, LeaseUntilUtc NVARCHAR(160) NULL, SentAtUtc NVARCHAR(160) NULL, LastRequestedAtUtc NVARCHAR(160) NOT NULL
);
CREATE UNIQUE INDEX UX_{{PREFIX}}payment_ReceiptId ON dbo.{{PREFIX}}payment_orders(ReceiptId) WHERE ReceiptId IS NOT NULL;
CREATE UNIQUE INDEX UX_{{PREFIX}}payment_LedgerTransactionId ON dbo.{{PREFIX}}payment_orders(LedgerTransactionId) WHERE LedgerTransactionId IS NOT NULL;
CREATE UNIQUE INDEX UX_{{PREFIX}}payment_BankReference ON dbo.{{PREFIX}}payment_orders(BankReference) WHERE BankReference IS NOT NULL;
