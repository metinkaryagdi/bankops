import type { ReactNode } from 'react';

const currencyFormatter = new Intl.NumberFormat('tr-TR', {
  minimumFractionDigits: 2,
  maximumFractionDigits: 2,
});

const dateTimeFormatter = new Intl.DateTimeFormat('tr-TR', {
  dateStyle: 'short',
  timeStyle: 'medium',
});

export function formatMoney(amount: number, currency = 'TRY'): string {
  return `${currencyFormatter.format(amount)} ${currency}`;
}

/** Kur gibi para birimi tasimayan sayilar icin: `formatNumber(34.3275, 4)` -> "34,3275". */
export function formatNumber(value: number, fractionDigits = 2): string {
  return value.toLocaleString('tr-TR', {
    minimumFractionDigits: fractionDigits,
    maximumFractionDigits: fractionDigits,
  });
}

export function formatDateTime(iso: string | null | undefined): string {
  if (!iso) return '—';
  const parsed = new Date(iso);
  return Number.isNaN(parsed.getTime()) ? '—' : dateTimeFormatter.format(parsed);
}

export function Money({ amount, currency = 'TRY' }: { amount: number; currency?: string }) {
  const tone = amount < 0 ? 'money money--negative' : 'money';
  return <span className={tone}>{formatMoney(amount, currency)}</span>;
}

export function Card({
  title,
  subtitle,
  actions,
  children,
}: {
  title?: ReactNode;
  subtitle?: ReactNode;
  actions?: ReactNode;
  children: ReactNode;
}) {
  return (
    <section className="card">
      {(title || actions) && (
        <header className="card__header">
          <div>
            {title && <h2 className="card__title">{title}</h2>}
            {subtitle && <p className="card__subtitle">{subtitle}</p>}
          </div>
          {actions && <div className="card__actions">{actions}</div>}
        </header>
      )}
      <div className="card__body">{children}</div>
    </section>
  );
}

type BadgeTone = 'neutral' | 'success' | 'warning' | 'danger' | 'info';

export function Badge({ tone = 'neutral', children }: { tone?: BadgeTone; children: ReactNode }) {
  return <span className={`badge badge--${tone}`}>{children}</span>;
}

export function StatusBadge({ status }: { status: string }) {
  const tone: BadgeTone = (() => {
    switch (status) {
      case 'Active':
      case 'Approved':
      case 'Completed':
      case 'Cleared':
      case 'Disbursed':
        return 'success';
      case 'Frozen':
      case 'Rejected':
      case 'Failed':
      case 'Escalated':
      case 'Critical':
        return 'danger';
      case 'Pending':
      case 'PendingApproval':
      case 'PendingRelease':
      case 'UnderReview':
      case 'CompletedWithWarnings':
      case 'Running':
      case 'High':
      case 'Medium':
        return 'warning';
      case 'RiskScored':
      case 'Open':
      case 'Low':
        return 'info';
      default:
        return 'neutral';
    }
  })();

  return <Badge tone={tone}>{status}</Badge>;
}

export function Field({
  label,
  hint,
  children,
}: {
  label: string;
  hint?: ReactNode;
  children: ReactNode;
}) {
  return (
    <label className="field">
      <span className="field__label">{label}</span>
      {children}
      {hint && <span className="field__hint">{hint}</span>}
    </label>
  );
}

export function Alert({
  tone = 'info',
  title,
  children,
}: {
  tone?: 'info' | 'success' | 'warning' | 'danger';
  title?: string;
  children: ReactNode;
}) {
  return (
    <div className={`alert alert--${tone}`} role={tone === 'danger' ? 'alert' : 'status'}>
      {title && <strong className="alert__title">{title}</strong>}
      <div>{children}</div>
    </div>
  );
}

export function EmptyState({ children }: { children: ReactNode }) {
  return <p className="empty">{children}</p>;
}

export function Spinner({ label = 'Yükleniyor...' }: { label?: string }) {
  return (
    <p className="spinner" role="status">
      {label}
    </p>
  );
}

export function DataTable<T>({
  rows,
  columns,
  empty = 'Kayıt bulunamadı.',
  rowKey,
}: {
  rows: T[];
  columns: { header: string; render: (row: T) => ReactNode; align?: 'left' | 'right' }[];
  empty?: string;
  rowKey: (row: T, index: number) => string;
}) {
  if (rows.length === 0) return <EmptyState>{empty}</EmptyState>;

  return (
    <div className="table-wrap">
      <table className="table">
        <thead>
          <tr>
            {columns.map((column) => (
              <th key={column.header} className={column.align === 'right' ? 'is-right' : undefined}>
                {column.header}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {rows.map((row, index) => (
            <tr key={rowKey(row, index)}>
              {columns.map((column) => (
                <td key={column.header} className={column.align === 'right' ? 'is-right' : undefined}>
                  {column.render(row)}
                </td>
              ))}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}
