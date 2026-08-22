// Backend sozlesmelerinin TypeScript karsiliklari.
// Kaynak: BankOps.Shared.Contracts (C#). Alan adlari camelCase'e cevrilir (System.Text.Json ayari).

export type Role =
  | 'Teller'
  | 'LoanOfficer'
  | 'BranchManager'
  | 'ComplianceOfficer'
  | 'BackOffice'
  | 'Admin';

export interface LoginResponse {
  accessToken: string;
  expiresAtUtc: string;
  /** Uzun omurlu oturum bileti. Sunucu yalnizca ozetini saklar. */
  refreshToken: string;
  refreshTokenExpiresAtUtc: string;
  userId: string;
  userName: string;
  fullName: string;
  role: Role;
  branchId: string | null;
  branchCode: string | null;
  branchName: string | null;
  /** Admin sifreyi sifirladiysa true. Bu ekranda kullanici baska hicbir sayfaya birakilmaz. */
  mustChangePassword: boolean;
}

export interface CurrentUserProfile {
  userId: string;
  userName: string;
  fullName: string;
  role: Role;
  branchId: string | null;
  branchCode: string | null;
  branchName: string | null;
  capabilities: string[];
  /** Sayfa yenilendiginde de zorunlu degisimin surdugunu bilmek icin — bkz. LoginResponse. */
  mustChangePassword: boolean;
}

/** `POST /auth/change-password` yaniti. */
export interface ChangePasswordResponse {
  /** Dusurulen acik oturum bileti sayisi (kendi biletimiz dahil). */
  revokedSessionCount: number;
}

export type AccountStatus = 'Active' | 'Frozen' | 'Closed';

export type AccountKind =
  | 'CustomerCurrent'
  | 'CustomerSavings'
  | 'GeneralLedgerAsset'
  | 'GeneralLedgerLiability'
  | 'GeneralLedgerIncome'
  | 'GeneralLedgerExpense';

export interface AccountListItem {
  accountId: string;
  accountNumber: string;
  ownerName: string;
  kind: AccountKind;
  currency: string;
  balance: number;
  heldAmount: number;
  availableBalance: number;
  status: AccountStatus;
  branchId: string;
  glCode: string | null;
  movementCount: number;
  lastActivityAtUtc: string;
}

export type MovementType =
  | 'Deposit'
  | 'Withdrawal'
  | 'TransferOut'
  | 'TransferIn'
  | 'InterestAccrual'
  | 'LoanDisbursement'
  | 'Reversal';

export interface StatementLine {
  transactionId: string;
  occurredAtUtc: string;
  movementType: MovementType;
  direction: 'Debit' | 'Credit';
  amount: number;
  balanceImpact: number;
  runningBalance: number;
  currency: string;
  counterpartyDescriptor: string | null;
  reference: string;
}

/**
 * Keyset (cursor) sayfalanmis liste zarfi.
 * `nextCursor` null ise sayfa sonudur. Toplam sayi BILINCLI olarak yoktur:
 * keyset'in amaci tabloyu bastan sona saymamaktir.
 */
export interface CursorPage<T> {
  items: T[];
  nextCursor: string | null;
  hasMore: boolean;
}

export interface AccountStatement {
  accountId: string;
  accountNumber: string;
  ownerName: string;
  currency: string;
  closingBalance: number;
  lines: StatementLine[];
  nextCursor: string | null;
  hasMore: boolean;
}

export interface ReplayedEvent {
  version: number;
  eventType: string;
  timestampUtc: string;
  amount: number | null;
  summary: string;
}

export interface AccountReplayReport {
  accountId: string;
  accountNumber: string;
  eventCount: number;
  streamVersion: number;
  projectedBalance: number;
  replayedBalance: number;
  projectedHeldAmount: number;
  replayedHeldAmount: number;
  isConsistent: boolean;
  verdict: string;
  events: ReplayedEvent[];
}

export interface MovementResponse {
  transactionId: string;
  balance: number;
  availableBalance: number;
  currency: string;
  wasIdempotentReplay: boolean;
}

export interface TransferResponse {
  transactionId: string;
  outcome: 'Completed' | 'PendingApproval';
  approvalRequestId: string | null;
  requiredApproverRole: string | null;
  sourceBalance: number;
  sourceAvailableBalance: number;
  currency: string;
  wasIdempotentReplay: boolean;
}

/** `GET /ledger/fx-rates` satiri. `customerRate` her zaman yabanci->TRY musteri kurudur. */
export interface FxRateListItem {
  foreignCurrency: string;
  midRate: number;
  spreadPercent: number;
  customerRate: number;
  updatedAtUtc: string;
}

/** `POST /ledger/transactions/convert` yaniti. Idempotent tekrarda `sourceCurrency` bos, tutarlar 0 doner. */
export interface ConvertCurrencyResponse {
  sourceTransactionId: string;
  targetTransactionId: string;
  sourceAmount: number;
  sourceCurrency: string;
  appliedRate: number;
  convertedAmount: number;
  spreadIncome: number;
  sourceBalance: number;
  targetBalance: number;
  wasIdempotentReplay: boolean;
}

export type ApprovalStatus = 'Pending' | 'Approved' | 'Rejected' | 'Cancelled';

export interface ApprovalListItem {
  approvalRequestId: string;
  requestType: string;
  referenceId: string;
  summary: string;
  amount: number | null;
  currency: string;
  makerUserId: string;
  makerRole: string;
  requiredRole: string;
  matchedRuleCode: string | null;
  branchId: string | null;
  status: ApprovalStatus;
  createdAtUtc: string;
  decidedAtUtc: string | null;
  checkerUserId: string | null;
  decisionComment: string | null;
  canCurrentUserDecide: boolean;
  blockedReason: string | null;
  canCurrentUserWithdraw: boolean;
}

export interface ApprovalRuleListItem {
  ruleId: string;
  code: string;
  requestType: string;
  minAmount: number;
  currency: string;
  requiredRole: Role;
  priority: number;
  description: string;
  isActive: boolean;
}

export type LoanStatus =
  | 'Draft'
  | 'UnderReview'
  | 'RiskScored'
  | 'PendingApproval'
  | 'Approved'
  | 'Rejected'
  | 'Disbursed';

export interface LoanApplicationListItem {
  applicationId: string;
  applicationNumber: string;
  customerName: string;
  requestedAmount: number;
  currency: string;
  termMonths: number;
  monthlyInstallment: number;
  status: LoanStatus;
  riskScore: number | null;
  riskGrade: string | null;
  branchId: string;
  loanOfficerId: string;
  createdAtUtc: string;
  updatedAtUtc: string;
  availableTransitions: LoanStatus[];
}

export interface LoanApplicationDetail extends LoanApplicationListItem {
  customerNationalId: string;
  annualInterestRatePercent: number;
  monthlyIncome: number;
  existingMonthlyDebt: number;
  totalRepayment: number;
  purpose: string;
  scoringStrategy: string | null;
  debtToIncomeRatio: number | null;
  scoringReasons: string[];
  approvalRequestId: string | null;
  decisionReason: string | null;
  disbursementAccountId: string | null;
  ledgerTransactionId: string | null;
  disbursedAtUtc: string | null;
}

export interface LoanScoringResponse {
  score: number;
  grade: string;
  strategy: string;
  debtToIncomeRatio: number;
  monthlyInstallment: number;
  reasons: string[];
  resultingStatus: LoanStatus;
}

export type RiskSeverity = 'Low' | 'Medium' | 'High' | 'Critical';

export type ComplianceCaseStatus =
  | 'Open'
  | 'UnderReview'
  | 'Cleared'
  | 'Escalated'
  | 'PendingRelease';

export interface ComplianceCaseListItem {
  caseId: string;
  caseNumber: string;
  accountId: string;
  accountNumber: string;
  transactionId: string | null;
  ruleCode: string;
  ruleName: string;
  severity: RiskSeverity;
  description: string;
  amount: number | null;
  currency: string;
  status: ComplianceCaseStatus;
  assignedToUserId: string | null;
  releaseApprovalRequestId: string | null;
  reviewNotes: string | null;
  branchId: string;
  createdAtUtc: string;
  updatedAtUtc: string | null;
}

export type EndOfDayStatus = 'Running' | 'Completed' | 'CompletedWithWarnings' | 'Failed';

export interface EndOfDayStepResult {
  name: string;
  succeeded: boolean;
  outcome: string;
  durationMs: number;
}

export interface EndOfDayResult {
  runId: string;
  businessDate: string;
  status: EndOfDayStatus;
  duration: string;
  steps: EndOfDayStepResult[];
  summary: DailySummarySnapshot | null;
}

/** Saklama politikasi sonucu (`POST /operations/retention/run`). */
export interface RetentionPolicyResult {
  name: string;
  retentionDays: number;
  removedCount: number;
  description: string;
  succeeded: boolean;
  durationMs: number;
}

export interface RetentionRunResult {
  ranAtUtc: string;
  totalRemoved: number;
  policies: RetentionPolicyResult[];
}

export interface DailySummarySnapshot {
  businessDate: string;
  journalEntryCount: number;
  totalDebits: number;
  totalCredits: number;
  isBalanced: boolean;
  accountCount: number;
  mismatchCount: number;
  interestAccountsProcessed: number;
  interestAccrued: number;
  currency: string;
  isClean: boolean;
}

export interface EndOfDayRunListItem {
  runId: string;
  businessDate: string;
  status: EndOfDayStatus;
  isManual: boolean;
  triggeredByUserId: string;
  startedAtUtc: string;
  completedAtUtc: string | null;
  steps: EndOfDayStepResult[];
}

export interface DailySummaryReportItem {
  reportId: string;
  businessDate: string;
  journalEntryCount: number;
  totalDebits: number;
  totalCredits: number;
  isBalanced: boolean;
  accountCount: number;
  mismatchCount: number;
  interestAccountsProcessed: number;
  interestAccrued: number;
  currency: string;
  isClean: boolean;
  generatedAtUtc: string;
}

/**
 * Teslim edilemeyip dead letter'a dusmus outbox satiri
 * (`GET /operations/outbox/dead-letters`).
 */
export interface OutboxDeadLetterItem {
  messageId: string;
  sequence: number;
  eventType: string;
  sourceModule: string;
  /** Olayi DOGURAN istegin korelasyon kimligi — denetim izinde zinciri bulmak icin. */
  correlationId: string | null;
  occurredAtUtc: string;
  attemptCount: number;
  lastError: string | null;
  payload: string;
}

export interface OutboxDeadLetterPage {
  totalCount: number;
  /** Kuyrukta bekleyen (henuz teslim edilmemis) mesaj sayisi — dispatcher sagligi. */
  pendingCount: number;
  items: OutboxDeadLetterItem[];
}

export interface RequeueOutboxMessageResult {
  messageId: string;
  eventType: string;
  sourceModule: string;
  previousAttemptCount: number;
  previousError: string | null;
  requeuedAtUtc: string;
}

export interface AuditLogItem {
  id: number;
  module: string;
  category: 'UserAction' | 'DomainEvent' | 'SystemJob' | 'SecurityEvent';
  eventType: string;
  occurredAtUtc: string;
  userId: string | null;
  userName: string | null;
  role: string | null;
  branchId: string | null;
  entityType: string | null;
  entityId: string | null;
  summary: string | null;
  correlationId: string | null;
  dataJson: string | null;
}

export interface BranchListItem {
  branchId: string;
  code: string;
  name: string;
  city: string;
  isActive: boolean;
  userCount: number;
}

export interface UserListItem {
  userId: string;
  userName: string;
  fullName: string;
  email: string;
  role: Role;
  branchId: string | null;
  branchCode: string | null;
  isActive: boolean;
  lastLoginAtUtc: string | null;
}

/**
 * `POST /identity/users/{id}/reset-password` yaniti. `temporaryPassword` DUZ METINDIR ve
 * YALNIZCA bu yanitta gorunur — sunucu onu hicbir yerde saklamaz.
 */
export interface ResetUserPasswordResult {
  temporaryPassword: string;
  revokedSessionCount: number;
}

export type NotificationSeverity = 'Info' | 'Success' | 'Warning' | 'Critical';

/** SignalR uzerinden gelen anlik yayin. Kalici satirin kimligini TASIMAZ. */
export interface NotificationMessage {
  kind: string;
  title: string;
  body: string;
  severity: NotificationSeverity;
  deepLink: string | null;
  referenceId: string | null;
  createdAtUtc: string;
}

/** Kullanicinin gelen kutusundaki kalici satir (`GET /notifications`). */
export interface NotificationInboxItem {
  notificationId: string;
  kind: string;
  title: string;
  body: string;
  severity: NotificationSeverity;
  deepLink: string | null;
  referenceId: string | null;
  createdAtUtc: string;
  readAtUtc: string | null;
  isRead: boolean;
}

export interface NotificationInboxResponse {
  items: NotificationInboxItem[];
  /** Liste kirpilmis olabilir; rozet daima GERCEK okunmamis sayisini gosterir. */
  unreadCount: number;
  nextCursor: string | null;
  hasMore: boolean;
}

/** Backend'in ProblemDetails uzantilariyla dondugu hata sozlesmesi. */
export interface ApiProblem {
  status: number;
  title: string;
  detail: string;
  errorCode?: string;
  errorType?: string;
  correlationId?: string;
}
