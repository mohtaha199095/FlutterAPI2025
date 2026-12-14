# Card Terminal (Visa/POS) Integration — Implementation Spec for Cursor

> **How to use:** Put this file in the repo at `docs/integrations/CARD_TERMINAL_INTEGRATION_SPEC.md`.
> Then run the phases in **Section 12** one by one in Cursor Agent, each prompt starting with:
> *"Read `docs/integrations/CARD_TERMINAL_INTEGRATION_SPEC.md` fully. Implement Phase N only. Follow existing project conventions."*
>
> **Stack:** Flutter (Riverpod, GoRouter, `mt_softs` widgets: `MyTextField`, `MySaveButton`, `MyAutoCompleteNEW`) + ASP.NET Core (.NET 8) + SQL Server + EF Core.
> **Provider:** Apex Payment Solutions (supplied via Network). Two official integration modes:
> - **WEB** — ApexECR Web Interface, SOAP/XML (doc v1.07)
> - **SERIAL** — Apex SmartPOS (A90) over USB/RS232, JSON frames (doc v2.04)
>
> ⚠️ Both vendor PDFs are marked CONFIDENTIAL — do **not** commit them to a public repo.

---

## 1. Goal (business flow)

1. Admin creates a **Payment Terminal** in Settings (e.g. `POS-VISA-01`), chooses connection mode (WEB / SERIAL / SIMULATOR), enters TID, MID, secure key, etc.
2. Admin links the terminal to a **Cash Drawer (POS ID)** and a **Payment Method** (e.g. "Visa / Card").
3. Cashier builds an invoice → selects payment method **Visa** → amount is sent to the terminal linked to *that cash drawer + that payment method*.
4. UI shows a blocking "Waiting for terminal…" dialog (live terminal messages, countdown).
5. **Approved** → invoice is saved with the card payment attached (RRN, auth code, masked PAN…).
   **Declined / Failed** → **big red full-screen alert** with reason; invoice NOT saved; cashier can Retry or Change payment method.
   **Unknown / Timeout** → amber "Checking transaction status…" → automatic recovery query (never assume declined).

---

## 2. Architecture (best practice)

**Rule #1: Backend is the orchestrator and single source of truth.** Flutter never talks to the terminal and never holds the merchant secure key.

```
Flutter (cashier) ──HTTP──► ASP.NET Core API ──► CardPaymentService (state machine, DB)
        ▲                                   │
        └────── SignalR /hubs/payments ◄────┤
                                            ├── ApexWebGateway    ──SOAP──► ApexECR Server ──► Terminal (by TID)
                                            ├── ApexSerialGateway ──SignalR──► POS Bridge Agent (cashier PC) ──USB COM──► A90 SmartPOS
                                            └── SimulatorGateway  (dev/test, no hardware)
```

### Why a "POS Bridge Agent" for SERIAL mode
The A90 is plugged into the **cashier PC via USB** (appears as a COM port, e.g. `Qualcomm HS-USB Android GPS 9020 (COM7)`). A cloud/server backend cannot open that COM port, and a Flutter **web** client cannot either. So:

- Build a tiny **.NET 8 Worker Service** (`Antigravity.PosBridge`) installed on each cashier PC that has a USB terminal.
- It connects **outbound** to the backend SignalR hub `/hubs/pos-agent` (no inbound firewall rules, works behind NAT).
- Backend sends commands (`Sale`, `Refund`, `Void`, `Settle`, `LastTxnStatus`, `StartSession`) to the specific agent; agent executes over serial and returns the result.
- Implement the serial protocol **natively in C#** with `System.IO.Ports` (spec in Section 6). Keep `ApexSerialEcr.dll` only as an optional fallback — it is Windows/.NET Framework–bound and hides errors.

WEB mode needs no agent: backend calls the ApexECR SOAP server directly and the server routes to the terminal by TID.

### Gateway abstraction (C#)
```csharp
public interface IPaymentTerminalGateway
{
    Task<TerminalHealthResult> HealthCheckAsync(PaymentTerminal t, CancellationToken ct);          // StartSession (serial) / GetVersion or light call (web)
    Task<TerminalTxnResult>   SaleAsync(PaymentTerminal t, TerminalSaleRequest r, CancellationToken ct);
    Task<TerminalTxnResult>   RefundAsync(PaymentTerminal t, TerminalSaleRequest r, CancellationToken ct);
    Task<TerminalTxnResult>   VoidAsync(PaymentTerminal t, string posInvoiceNumber, string ecrRef, CancellationToken ct);
    Task<TerminalSettleResult> SettleAsync(PaymentTerminal t, string ecrRef, CancellationToken ct);
    Task<TerminalTxnResult>   GetStatusAsync(PaymentTerminal t, RecoveryQuery q, CancellationToken ct); // LAST_TXN_STATUS (serial) / Enquiry (web)
    Task<bool>                CancelAsync(PaymentTerminal t, CancellationToken ct);                   // web: CancelLastRequest; serial: not supported → false
}
```
`PaymentTerminalGatewayFactory` resolves by `terminal.ConnectionMode`. All gateways map vendor responses into the **same normalized `TerminalTxnResult`**.

---

## 3. Database (EF Core, SQL Server)

### 3.1 `PaymentTerminals`
| Column | Type | Notes |
|---|---|---|
| Id | Guid PK | |
| Code / Name | nvarchar(30)/(100) | `POS-VISA-01` |
| Provider | int enum | `ApexNetwork = 1` (extensible) |
| ConnectionMode | int enum | `Web=1, Serial=2, Simulator=99` |
| BranchId | Guid FK | |
| Tid | nvarchar(8) | required |
| Mid | nvarchar(15) | required (web), optional (serial) |
| MerchantSecureKeyEncrypted | nvarchar(max) | **encrypt with ASP.NET Data Protection**; never returned to client (return `hasSecureKey: bool`) |
| CurrencyNumericCode | nvarchar(3) | e.g. `784` AED, `400` JOD — confirm with provider |
| CurrencyDecimals | tinyint | AED=2, JOD=3 |
| SoapEndpointUrl | nvarchar(500) | web only |
| AgentId | Guid? FK → PosAgents | serial only |
| ComPortName | nvarchar(20) | serial, e.g. `COM7` |
| BaudRate / DataBits / Parity / StopBits | int | defaults 115200, 8, None, One |
| AckTimeoutSec (T1) / ResponseTimeoutSec (T2) / RetryCount | int | defaults 5 / 60 / 3 — **T2 configurable up to 120** (PIN entry can be slow) |
| PrintPosReceipt | tinyint | 0 none, 1 merchant, 2 customer, 3 both |
| ReceiptNoteMode | tinyint | 0–4 (web) |
| PrinterWidth | int | default 40 |
| SendMirrorMessages | bit | serial "Y" → live terminal prompts |
| IsActive | bit | |
| LastHealthStatus / LastHealthCheckAt | nvarchar / datetime2 | |
| RowVersion | rowversion | |

### 3.2 `PosAgents` (serial bridge PCs)
`Id, Name, MachineName, ApiKeyHash, LastSeenAt, AgentVersion, IsOnline (computed from LastSeenAt < 60s), IsActive`.

### 3.3 `CashDrawerPaymentTerminals` (the link the user asked for)
| Column | Notes |
|---|---|
| Id | |
| CashDrawerId | FK → existing CashDrawer/POS |
| PaymentMethodId | FK → existing PaymentMethod |
| PaymentTerminalId | FK |
| IsActive | |
Unique index: `(CashDrawerId, PaymentMethodId)` where IsActive = 1 → exactly one terminal per drawer+method.

### 3.4 `PaymentMethods` (extend existing table)
Add `IntegrationType` int enum: `None=0, CardTerminal=1` (future: `Wallet`, `Link`…). Only methods with `CardTerminal` trigger the terminal flow.

### 3.5 `CardPaymentTransactions` (audit + state)
| Column | Notes |
|---|---|
| Id | Guid |
| IdempotencyKey | nvarchar(64), **unique** — from Flutter, prevents double charge on double-tap/retry |
| EcrReference | nvarchar(30), **unique** — sent to terminal as `ref`/`ReferenceNumber` |
| TxnType | enum `Sale, Refund, Void, Settlement, StatusQuery` |
| Status | enum — see 4.1 |
| TerminalId, CashDrawerId, ShiftId, UserId, BranchId, PaymentMethodId | FKs |
| InvoiceId | Guid? — null until the invoice is saved and linked |
| DraftReference | nvarchar(50) — cart/draft identifier from Flutter |
| OriginalTransactionId | Guid? — for Void/Refund |
| RequestedAmount / ApprovedAmount | decimal(18,3) |
| CurrencyCode | nvarchar(3) |
| ResponseCode / ResponseText | `00` = approved |
| Rrn, AuthCode, PosInvoiceNumber, BatchNumber, Stan | from terminal |
| MaskedPan | `470468******4250` only |
| CardScheme / IssuerName, CardType (L/F), EntryMode, CvmMethod | |
| IsDcc, DccJson, EmvAid, EmvAppName, EmvTvr | |
| ReceiptText | nvarchar(max) — web `PosReceipt` |
| RawRequestMasked / RawResponseMasked | nvarchar(max) — **strip secure key, PanEncrypted, ExpDateEncrypted** before saving |
| ErrorMessage | |
| CreatedAt, SentAt, CompletedAt | datetime2 (UTC) |
| RowVersion | rowversion |

**PCI rule:** never store full PAN, `PanEncrypted`, `PosExpDateEncrypted`, or the secure key in logs/DB. Add a Serilog destructuring policy / masking helper.

### 3.6 `TerminalSettlements`
`Id, TerminalId, ShiftId?, UserId, EcrReference, Status, ResponseCode, ResponseText, BatchNumber, RawResponseMasked, CreatedAt`.

---

## 4. Payment state machine & rules

### 4.1 Statuses
```
Created → Sent → AwaitingCard → Approved ──► LinkedToInvoice
                              → Declined
                              → Failed        (transport/web error, terminal never processed)
                              → Unknown  ──► (recovery) → Approved | Declined | Unknown(manual review)
                              → Cancelled
Approved ──► Voided (same batch) / Refunded
```

### 4.2 Hard rules (must implement)
1. **One active transaction per terminal.** Use a per-terminal lock (`SemaphoreSlim` keyed by TerminalId in a singleton + DB check that no row is in `Sent/AwaitingCard` for that terminal). Second request → HTTP 409 "Terminal busy".
2. **Idempotency.** `POST /card-payments` with an existing `IdempotencyKey` returns the existing transaction — never sends to terminal twice.
3. **Unknown ≠ Declined.** Timeout, `PosRespStatus = -1`, lost connection after send, or no final response within T2 → status `Unknown` → run **recovery** automatically:
   - SERIAL: `LAST_TXN_STATUS` with `ref = EcrReference`
   - WEB: `Enquiry` with `OrigInvoiceNumber` + `OrigRrn` (if known) — if not known, show manual-entry recovery dialog (cashier types invoice no. + RRN from terminal receipt; this is exactly what the Apex doc intends).
   - Cashier **cannot start a new card payment on that drawer** until the Unknown is resolved or a supervisor marks it reviewed.
4. **Amount check.** If `ApprovedAmount != RequestedAmount` → treat as Approved but flag `AmountMismatch`, show warning, require supervisor action (void or accept).
5. **Approved decision** (normalized): approved only if
   - WEB: `WebResponseStatus` is `Success`/`0` **and** `PosRespStatus == 1`
   - SERIAL: `code == "00"` **and** (`isApproved == true` if present) **and** `isReversal != true` **and** `isVoided != true`
6. **Invoice linking.** Invoice save endpoint accepts `cardPaymentTransactionId` per card tender and validates in the same DB transaction: status Approved, same CashDrawer, same amount, `InvoiceId IS NULL` (consume once). Then sets `InvoiceId`.
7. **Orphan approved payments.** Approved but not linked within 10 min (app crash, network drop) → `OrphanPaymentWorker` flags it; show banner on the drawer + supervisor screen: **Attach to invoice** or **Void**. Never silently lose an approved card payment.
8. **Void vs Refund.** Void only if the original is in the current (unsettled) batch; after settlement use Refund.
9. **Settlement** from Settings (per terminal) and optionally auto-prompted at **shift/drawer close**. Block settlement while any txn is Sent/AwaitingCard/Unknown.
10. **Split tender.** Only the card portion goes to the terminal; cash portion saves normally.
11. **Amount formatting.** Round to `CurrencyDecimals` using `MidpointRounding.AwayFromZero`; format with invariant culture (`.` decimal separator) — Arabic locale must not produce `,` or Arabic digits.
12. **EcrReference format** (≤ 30 chars, unique): `{DrawerCode}-{yyMMddHHmmss}-{4 random}` e.g. `D01-261029143015-7K2Q`. Invoice number sent to terminal = draft/invoice number (≤ 6 chars for web `InvoiceNumber`, ≤ 30 for printer field — truncate safely).

---

## 5. WEB mode — ApexECR SOAP (doc v1.07)

### 5.1 Setup
- **WSDL is NOT included** in the PDF ("Appendix A" is missing) → request the WSDL URL + test endpoint from Apex/Network. Generate the client with `dotnet-svcutil <wsdl>` into `Infrastructure/Payments/Apex/Web/Generated/`. Use `System.ServiceModel.Http` (works on .NET 8 Linux/Windows).
- Service client name in sample: `EcrInterface.EcrComInterfaceClient`. Operations seen: `Sale(FinancialTxnRequest)` (with `TransactionType` SALE/REFUND/PREAUTH/COMPLETION/VOID), `CardVerification`, `Enquiry`, `Settlement`, `CancelLastRequest`.
- Set binding `SendTimeout`/`ReceiveTimeout` = `ResponseTimeoutSec + 15s`. Create client per call, always `Close()`/`Abort()` in finally.

### 5.2 Request mapping
| Our field | SOAP field |
|---|---|
| Terminal.Tid / Mid / SecureKey / Currency | `Config.Tid / Mid / MerchantSecureKey / EcrCurrencyCode` (all **M**) |
| User.UserName / FullName | `Config.EcrTillerUserName / EcrTillerFullName` |
| Terminal.PrinterWidth | `Printer.PrinterWidth` (**M**) |
| Terminal.PrintPosReceipt | `Printer.EnablePrintPosReceipt` (doc shows both bool and 0–3 int → follow WSDL type) |
| Invoice/draft no. | `Printer.InvoiceNumber` |
| EcrReference | `Printer.ReferenceNumber` |
| TxnType | `TransactionType` |
| Amount | `EcrAmount` (decimal) — M for SALE/REFUND/PREAUTH/COMPLETION |
| Original POS invoice (Void/Completion) | `InvoiceNumber` |

### 5.3 Response mapping
`WebResponseStatus` (`Success`/`0` or `Failed`/`99` — **handle both string and numeric**), `WebResponseErrorDesc`, `PosAmount`, `PosCurrencyCode`, `PosRRN`, `PosAuthCode`, `PosRespCode`, `PosRespText`, `PosRespStatus` (−1 unknown / 0 declined / 1 approved), `PosInvoiceNumber`, `PosCVMId`, `PosTxnName`, `PosBatchNumber`, `PosStan`, `PosDate` (yyyyMMdd), `PosTime` (HHmmss), `PosReceipt`, `CardData{PosCardEntryModeId, PosIssuerName, PosPan, …}`, `EmvData{…}`, `DccData{…}`.

Web entry mode map: `0 Unknown, 1 Manual, 2 Swipe, 3 Chip, 4 Fallback, 5 Contactless, 6 Mobile`.
Web DCC indicator: `0 Unknown, 1 Not eligible, 2 Eligible-not accepted, 3 Accepted`.
CVM: `0 Unknown, 1 Signature, 2 Online PIN, 3 Offline PIN, 9 No CVM`.

### 5.4 Cancel
WEB supports `CancelLastRequest` → expose Cancel button in Flutter while AwaitingCard. After cancel, still run a status Enquiry before marking `Cancelled`.

---

## 6. SERIAL mode — Apex SmartPOS A90 (doc v2.04)

### 6.1 Port
115200 baud, 8 data bits, no parity, 1 stop bit, no handshake. A90 shows as `Qualcomm HS-USB Android GPS 9020 (COMx)` (not the DIAG port).

### 6.2 Frame
```
STX(0x02) | PROTOCOL(0x01) | LENGTH(2 bytes, BIG-ENDIAN) | JSON (UTF-8) | ETX(0x03) | LRC(1 byte)
LRC = XOR of every byte from PROTOCOL through ETX (STX excluded)
```
Control chars: `ACK 0x06`, `NAK 0x15`, `ENQ 0x05`, `EOT 0x04`, `DLE 0x10`. Max JSON 65535 bytes.

**Unit-test vector (verified from vendor sample):**
```
JSON: {"key":"","datetime":"20200101234559","username":"flan","fullname":"Flan AlFlany","curr":"400","inv":"00021","ref":"ref_001","tid":"11111111","mid":"111111111111111","msg":"SALE","amt":10.123}
Header: 02 01 00 C0   (length = 0x00C0 = 192 bytes)
Trailer: 03 D4        (LRC = 0xD4)
```
The serializer must produce **compact JSON with exactly this field order** to reproduce the test (`JsonSerializerOptions { WriteIndented = false }`, amount as JSON number).

### 6.3 Link-layer handshake
1. Sender writes frame, waits for ACK within **T1 = 5s**. NAK or timeout → resend, max **3** retries → transport error.
2. Receiver validates LRC/format → sends ACK (or NAK) **immediately, before processing**.
3. After request ACK, wait up to **T2 = 60s** (configurable) for the response frame; on receipt send ACK.
4. With `sendMirrorMsg: "Y"` the terminal sends intermediate frames `msg: "MSG_MIRRORING"` with `title`/`text` → ACK each, forward to Flutter as live status ("Insert card", "Enter PIN"…), and **reset/extend the T2 timer** on each mirror message. Keep waiting for the final response.
5. Discard garbage bytes until STX; handle partial reads (buffer until full frame).

### 6.4 Session
Send `START` before every transaction (or on agent start + every 5 min as heartbeat) to validate connectivity. Failure → terminal offline → block card payment with red alert "Terminal POS-VISA-01 not reachable".

### 6.5 Messages (`msg`)
| msg | Required request fields | Notes |
|---|---|---|
| `START` | tid, datetime (yyyyMMddHHmmss), curr | optional mid, key, username, Fullname, ref, sendMirrorMsg |
| `SALE` | tid, datetime, username, amt, curr, ref | optional mid, key, printPosReceipt, fullname, sendMirrorMsg, inv |
| `REFUND` | same as SALE | |
| `VOID` | same + original `inv` | ⚠️ PDF table says `"SALE"` for Void — **confirm with Apex it is `"VOID"`** |
| `SETTLE` | tid, datetime, username, fullname, curr, ref | |
| `LAST_TXN_STATUS` | tid, datetime, username | `ref` empty → last txn; `ref` set → that specific txn (**use this for recovery**) |

Response fields: `code` (`"00"` approved), `description`, `amt`, `ref`/`ecrRef` (echo), `cardSlot`, `pan`, `issuerName`, `cardtype` (L/F), `clientName`, `isDCC`, `hostTid`, `hostMid`, `Serial`, `inv`, `batchNum`, `rrn`, `authCode`, `isApproved`, `isReversal`, `isVoided`, `isOffline`, `dcc{indicator, chca, chcn, comm, markup, chta, exch}`, `emv{aid, tvr, appName}`, `extra`.

Serial cardSlot map: `1 Manual, 2 Swipe, 3 Chip, 4 Contactless, 5 QR` (**differs from web codes** → map per provider into one `EntryMode` enum).
Serial DCC indicator: `Y/N`. Settlement `isApproved` may arrive as **string** "True"/"False" → tolerant JSON converter.

### 6.6 Serial specifics
- No cancel command → Flutter Cancel button disabled for serial ("Cancel on the terminal").
- The agent processes one command at a time per COM port (Channel/queue).
- Agent reconnects SignalR with exponential backoff; reports `LastSeenAt` heartbeat every 20s.

---

## 7. Backend API (ASP.NET Core)

### Settings (permission: `PaymentTerminals.Manage`)
```
GET    /api/payment-terminals
GET    /api/payment-terminals/{id}
POST   /api/payment-terminals
PUT    /api/payment-terminals/{id}            (secureKey optional; blank = keep existing)
DELETE /api/payment-terminals/{id}            (soft delete; block if linked & has open txns)
POST   /api/payment-terminals/{id}/test       → HealthCheck (START / web ping), returns status + latency
POST   /api/payment-terminals/{id}/settle
GET    /api/pos-agents                         (online/offline)
POST   /api/pos-agents                         → returns one-time API key for agent install

GET    /api/cash-drawers/{id}/payment-terminals
PUT    /api/cash-drawers/{id}/payment-terminals   body: [{ paymentMethodId, paymentTerminalId, isActive }]
```

### Cashier flow (permission: `Sales.CardPayment`)
```
GET  /api/card-payments/resolve-terminal?cashDrawerId=&paymentMethodId=
     → { requiresTerminal, terminal{ id, name, mode, isOnline, supportsCancel } }

POST /api/card-payments                 → 202 Accepted { transactionId, status }
     body { idempotencyKey, cashDrawerId, paymentMethodId, amount, draftReference, invoiceNumber? }

GET  /api/card-payments/{id}            → current normalized state (polling fallback)
POST /api/card-payments/{id}/cancel     (web only)
POST /api/card-payments/{id}/recover    body { posInvoiceNumber?, rrn? }  (manual enquiry)
POST /api/card-payments/{id}/void
POST /api/card-payments/{id}/refund     body { amount }
GET  /api/card-payments/open?cashDrawerId=   → Unknown / Orphan items to resolve
```
`POST /api/card-payments` returns immediately; the terminal call runs in a **background channel worker** (`Channel<CardPaymentJob>` + `BackgroundService`) — never hold an HTTP request open for 60+ seconds.

### Invoice save (existing endpoint, extend)
Payment lines get `cardPaymentTransactionId`. Validation per rule 4.2.6 inside the same `IDbContextTransaction`.

### SignalR
- `/hubs/payments` (cashier clients, join group `drawer:{cashDrawerId}`):
  - `PaymentStatusChanged { transactionId, status, responseCode, responseText, approvedAmount, maskedPan, authCode, rrn }`
  - `TerminalMessage { transactionId, title, text }` (mirror messages)
- `/hubs/pos-agent` (agents authenticate with API key header): server→agent `ExecuteCommand(commandId, terminalConfig, payload)`; agent→server `CommandResult(commandId, result)`, `MirrorMessage(commandId, title, text)`, `Heartbeat(...)`.

### Background workers
- `CardPaymentWorker` — processes jobs, calls gateway, updates status, pushes SignalR.
- `PaymentRecoveryWorker` — on app start + every 1 min: any txn stuck in `Sent/AwaitingCard` beyond T2+30s → mark Unknown → auto recovery.
- `OrphanPaymentWorker` — rule 4.2.7.
- `AgentHealthWorker` — marks agents offline.

### Logging
Serilog with `TransactionId`, `TerminalId`, `EcrReference` enrichers; masked payloads only.

---

## 8. Flutter implementation

### 8.1 Structure
```
lib/features/payment_terminals/
  data/models/        payment_terminal.dart, pos_agent.dart, drawer_terminal_link.dart, card_payment_txn.dart (+ enums)
  data/repositories/  payment_terminal_repository.dart, card_payment_repository.dart
  data/services/      payments_hub_service.dart   (signalr_netcore package; auto-reconnect; fallback polling every 2s)
  providers/          terminals_provider.dart, card_payment_controller.dart (StateNotifier/AsyncNotifier)
  presentation/settings/  terminals_list_page.dart, terminal_form_page.dart, drawer_terminal_links_page.dart
  presentation/pos/       card_payment_dialog.dart, payment_result_overlay.dart, recovery_dialog.dart
```
Add GoRouter routes under Settings: `/settings/payment-terminals`, `/settings/payment-terminals/:id`, `/settings/cash-drawers/:id/terminals`. Use `MyTextField`, `MySaveButton`, `MyAutoCompleteNEW` (payment method, cash drawer, agent pickers).

### 8.2 Settings — Terminal form
Sections: **General** (code, name, branch, active) · **Connection** (mode dropdown; show SOAP URL for Web; Agent + COM port + serial params for Serial; nothing for Simulator) · **Merchant** (TID, MID, secure key as obscured field with "••• set" placeholder, currency code, decimals) · **Receipt** (print option 0–3, note mode, printer width) · **Timeouts** (T1, T2, retries) · buttons: **Save**, **Test connection** (green/red chip with latency), **Settle now**.

### 8.3 Settings — Cash drawer link
Grid: payment methods (only `IntegrationType == CardTerminal`) × terminal selector, active toggle. Validate one terminal per drawer+method.

### 8.4 POS payment flow
1. Cashier picks payment method. If `resolve-terminal.requiresTerminal`:
   - No terminal linked → red alert "No card terminal is linked to this cash drawer for Visa".
   - Terminal/agent offline → red alert, block.
2. Generate `idempotencyKey` (uuid v4) once per payment attempt; reuse on network retry.
3. `POST /card-payments` → open **non-dismissible** `CardPaymentDialog`:
   - Amount (large), terminal name, animated card icon, live `TerminalMessage` text, countdown (T2), Cancel button (web only).
4. Result:
   - **Approved** → green check (1.5s) → auto-continue invoice save with `cardPaymentTransactionId` → print/show receipt (optionally include masked PAN, auth code, RRN).
   - **Declined/Failed** → **`PaymentResultOverlay` full-screen red** (`Colors.red.shade700` background, white 64px icon, title "PAYMENT DECLINED" / "TERMINAL ERROR", `responseText` + code, amount). Buttons: **Retry** (new idempotency key), **Change payment method**, **Close**. Play error sound + haptic. Invoice is **not** saved; cart stays intact.
   - **Unknown** → amber overlay "Checking transaction status…" with spinner; auto recovery result → Approved/Declined as above; if still unknown → `RecoveryDialog` (enter POS invoice no. + RRN from terminal slip) and supervisor notice.
5. App restart/drawer open → call `GET /card-payments/open` → force-resolve Unknown/Orphan items before new card sales.
6. Bilingual strings (AR/EN), RTL-safe layout; amounts formatted with invariant digits.

---

## 9. Security checklist
- Secure key encrypted at rest (Data Protection, keys persisted to DB/Key Vault), write-only in API.
- Agent API key hashed; agent only receives terminal config for its own terminals.
- Permissions: manage terminals, settle, void/refund (supervisor), resolve unknown/orphan (supervisor).
- HTTPS only for SOAP endpoint in production (if Apex supports).
- Audit every Void/Refund/Settle/manual recovery with user + reason.
- No PAN/expiry/encrypted card blobs in logs, DB, or Flutter state.

---

## 10. Vendor doc inconsistencies — handle defensively & confirm with Apex/Network
| # | Issue | Handling |
|---|---|---|
| 1 | WSDL (Appendix A) missing | Request WSDL + UAT endpoint before Phase 3 |
| 2 | `WebResponseStatus` shown as `Success` in XML but `0/99` in table | Accept both |
| 3 | Serial VOID table says `msg: "SALE"` | Confirm; default `"VOID"`, make it configurable |
| 4 | Entry-mode codes differ web (0–6) vs serial (1–5, 5=QR) | Provider-specific mappers |
| 5 | DCC indicator 0–3 (web) vs Y/N (serial) | Normalize to enum |
| 6 | Settlement `isApproved` is String in serial | Tolerant converter |
| 7 | `EnablePrintPosReceipt` bool in sample, int 0–3 in table | Follow WSDL |
| 8 | Currency default 400 (JOD) | Confirm terminal currency for UAE (784 AED) & decimals |
| 9 | Enquiry sample XML is malformed | Rely on WSDL |
| 10 | DLL `Refund` returns `EcrRsp_Sale`; `Settle(null)` vs `Settle()` | Irrelevant if native protocol used |

---

## 11. Testing
- **SimulatorGateway** (ConnectionMode = Simulator) with configurable outcome by amount cents: `.00` approve, `.01` decline (code `05`), `.02` timeout→Unknown→recovery approves, `.03` Unknown→recovery declines, `.04` amount mismatch, `.05` terminal offline. Adds 3–8s delay + fake mirror messages. Lets full UI flow be built with no hardware.
- Unit tests: frame builder/parser (Section 6.2 vector → `02 01 00 C0 … 03 D4`), LRC, partial/garbage byte handling, ACK/NAK/retry logic (fake serial stream), response normalization (web + serial), amount rounding per currency, EcrReference uniqueness/length.
- Integration tests: idempotency, terminal-busy 409, invoice-link validation (consume-once, amount, drawer), orphan detection.
- UAT with real A90 / ApexECR test server: approve, decline, remove card mid-txn, pull USB cable mid-txn (must end Unknown → recovery), settlement, void same batch, refund after settlement.

---

## 12. Phased Cursor prompts

**Phase 1 — Domain & DB (backend)**
Create entities, enums, EF configurations, migration for Sections 3.1–3.6 + `IntegrationType` on PaymentMethods. Add encryption service for the secure key. No gateways yet.

**Phase 2 — Settings API + Flutter settings screens**
Section 7 settings endpoints, DTOs (secure key write-only), validation, permissions. Flutter Section 8.2–8.3 pages, providers, routes.

**Phase 3 — Gateway abstraction + Simulator + CardPaymentService**
`IPaymentTerminalGateway`, factory, `SimulatorGateway`, normalized result models, state machine, per-terminal lock, idempotency, background worker, SignalR `/hubs/payments`, cashier endpoints, recovery/orphan workers.

**Phase 4 — Flutter POS payment flow**
Section 8.4 end-to-end against the Simulator: dialog, SignalR + polling fallback, red/amber/green overlays, invoice save with `cardPaymentTransactionId`, open-items check on startup.

**Phase 5 — Apex WEB gateway (SOAP)**
Generate client from WSDL, implement Section 5 mapping, cancel, enquiry-based recovery, tests.

**Phase 6 — POS Bridge Agent + Apex SERIAL gateway**
New project `Antigravity.PosBridge` (.NET 8 Worker, Windows Service), native serial protocol (Section 6) with tests incl. the D4 vector, SignalR agent hub, `ApexSerialGateway`, agent registration UI, installer notes (sc.exe / MSI).

**Phase 7 — Void/Refund/Settlement + shift close + reports**
Supervisor actions, settle-at-drawer-close prompt, card transactions report (by drawer/terminal/day/batch) reconciling with terminal settlement totals.

**Acceptance criteria (all phases)**
- Invoice is saved **only** when the card txn is Approved and linked exactly once.
- A lost/unknown response never results in a silent double charge or a lost approved payment.
- Declines show a full-screen red alert with the terminal's reason; cart preserved.
- Secure key and card data never reach Flutter or logs.
- Everything works end-to-end in Simulator mode without hardware.
