
CREATE TABLE {{PREFIX}}payment_orders (
 OrderId TEXT NOT NULL PRIMARY KEY, PlayerId TEXT NOT NULL, RequestKey TEXT NOT NULL,
 SnapshotJson TEXT NOT NULL, SnapshotMac TEXT NOT NULL, KeyId TEXT NOT NULL,
 Status TEXT NOT NULL, CreatedAtUtc TEXT NOT NULL, ExpiresAtUtc TEXT NOT NULL,
 ReportedAtUtc TEXT NULL, ApprovedAtUtc TEXT NULL, ReceiptId TEXT NULL UNIQUE,
 LedgerTransactionId TEXT NULL UNIQUE, BankReference TEXT NULL UNIQUE,
 ReviewedBy TEXT NULL, ReviewReason TEXT NULL, ApprovalMac TEXT NULL, LedgerEntryHash TEXT NULL,
 PlayerReadAtUtc TEXT NOT NULL, AdminReadAtUtc TEXT NOT NULL, UNIQUE(PlayerId, RequestKey)
);
CREATE INDEX IX_{{PREFIX}}payment_player ON {{PREFIX}}payment_orders(PlayerId, CreatedAtUtc);
CREATE INDEX IX_{{PREFIX}}payment_status ON {{PREFIX}}payment_orders(Status, CreatedAtUtc);
CREATE TABLE {{PREFIX}}payment_messages (
 Id TEXT NOT NULL PRIMARY KEY, OrderId TEXT NOT NULL REFERENCES {{PREFIX}}payment_orders(OrderId),
 SenderRole TEXT NOT NULL, MessageText TEXT NOT NULL, CreatedAtUtc TEXT NOT NULL,
 RequestKey TEXT NOT NULL, UNIQUE(OrderId, SenderRole, RequestKey)
);
CREATE INDEX IX_{{PREFIX}}payment_messages_order ON {{PREFIX}}payment_messages(OrderId, CreatedAtUtc, Id);
CREATE TABLE {{PREFIX}}payment_mail (
 OrderId TEXT NOT NULL PRIMARY KEY REFERENCES {{PREFIX}}payment_orders(OrderId),
 Status TEXT NOT NULL, Attempts INTEGER NOT NULL DEFAULT 0, AvailableAtUtc TEXT NOT NULL,
 Lease TEXT NULL, LeaseUntilUtc TEXT NULL, SentAtUtc TEXT NULL, LastRequestedAtUtc TEXT NOT NULL
);
