import { useState } from 'react';
import { api } from '../api/client';
import { useApiQuery, useCommand } from '../api/useApi';
import type {
  ApprovalRuleListItem,
  BranchListItem,
  ResetUserPasswordResult,
  Role,
  UserListItem,
} from '../api/types';
import { Alert, Badge, Card, DataTable, Field, Money, Spinner, StatusBadge, formatDateTime } from '../components/ui';

const ROLES: Role[] = ['Teller', 'LoanOfficer', 'BranchManager', 'ComplianceOfficer', 'BackOffice', 'Admin'];

export function AdminPage() {
  const users = useApiQuery<UserListItem[]>('/identity/users');
  const branches = useApiQuery<BranchListItem[]>('/identity/branches');
  const rules = useApiQuery<ApprovalRuleListItem[]>('/approvals/rules');
  const command = useCommand();

  const [draftRules, setDraftRules] = useState<Record<string, string>>({});
  const resetCommand = useCommand();
  const [resetResult, setResetResult] = useState<{ userName: string; temporaryPassword: string } | null>(null);

  async function resetPassword(row: UserListItem) {
    if (
      !window.confirm(
        `${row.userName} için geçici bir şifre oluşturulacak ve kullanıcının açık oturumları düşürülecek. Devam edilsin mi?`,
      )
    ) {
      return;
    }

    setResetResult(null);

    const result = await resetCommand.run(() =>
      api.post<ResetUserPasswordResult>(`/identity/users/${row.userId}/reset-password`),
    );

    if (result) {
      setResetResult({ userName: row.userName, temporaryPassword: result.temporaryPassword });
    }
  }

  async function saveRule(rule: ApprovalRuleListItem) {
    const raw = draftRules[rule.ruleId];
    const minAmount = raw === undefined ? rule.minAmount : Number(raw);

    if (!Number.isFinite(minAmount) || minAmount < 0) {
      window.alert('Eşik geçerli bir sayı olmalıdır.');
      return;
    }

    await command.run(
      () =>
        api.put<void>(`/approvals/rules/${rule.ruleId}`, {
          minAmount,
          requiredRole: rule.requiredRole,
          priority: rule.priority,
          description: rule.description,
          isActive: rule.isActive,
        }),
      'Kural güncellendi. Yeni eşik ANINDA geçerlidir; deploy gerekmez.',
    );

    rules.reload();
  }

  return (
    <>
      <Card
        title="Onay eşikleri"
        subtitle="Eşikler veri olarak saklanır. Burada değiştirilen değer bir sonraki işlemde uygulanır."
      >
        {command.error && <Alert tone="danger">{command.error}</Alert>}
        {command.success && <Alert tone="success">{command.success}</Alert>}

        {rules.loading ? (
          <Spinner />
        ) : (
          <DataTable
            rows={rules.data ?? []}
            rowKey={(row) => row.ruleId}
            columns={[
              { header: 'Kod', render: (row) => <span className="mono">{row.code}</span> },
              { header: 'İşlem tipi', render: (row) => row.requestType },
              { header: 'Mevcut eşik', align: 'right', render: (row) => <Money amount={row.minAmount} currency={row.currency} /> },
              { header: 'Onaylayan', render: (row) => <Badge>{row.requiredRole}</Badge> },
              { header: 'Öncelik', align: 'right', render: (row) => row.priority },
              {
                header: 'Yeni eşik',
                render: (row) => (
                  <div className="row">
                    <input
                      type="number"
                      step="1000"
                      min="0"
                      defaultValue={row.minAmount}
                      onChange={(e) => setDraftRules((current) => ({ ...current, [row.ruleId]: e.target.value }))}
                      style={{ width: 140 }}
                    />
                    <button type="button" className="small" disabled={command.busy} onClick={() => saveRule(row)}>
                      Kaydet
                    </button>
                  </div>
                ),
              },
            ]}
          />
        )}
      </Card>

      <div className="grid">
        <Card title="Kullanıcılar" actions={<button type="button" className="ghost small" onClick={users.reload}>Yenile</button>}>
          {resetCommand.error && <Alert tone="danger">{resetCommand.error}</Alert>}

          {resetResult && (
            <Alert tone="success" title={`${resetResult.userName} için geçici şifre üretildi`}>
              <p>
                Geçici şifre: <strong className="mono">{resetResult.temporaryPassword}</strong>
              </p>
              <p className="empty">
                Bu değer YALNIZCA burada görünür, sunucu saklamaz. Kullanıcıya kanal dışı ilet;
                ilk girişte kendi şifresini koyması zorunlu tutulacak.
              </p>
              <button type="button" className="small" onClick={() => setResetResult(null)}>
                Kapat
              </button>
            </Alert>
          )}

          {users.loading ? (
            <Spinner />
          ) : users.error ? (
            <Alert tone="danger">{users.error}</Alert>
          ) : (
            <DataTable
              rows={users.data ?? []}
              rowKey={(row) => row.userId}
              columns={[
                { header: 'Kullanıcı', render: (row) => <span className="mono">{row.userName}</span> },
                { header: 'Ad soyad', render: (row) => row.fullName },
                { header: 'Rol', render: (row) => <Badge tone="info">{row.role}</Badge> },
                { header: 'Şube', render: (row) => row.branchCode ?? '—' },
                { header: 'Durum', render: (row) => <StatusBadge status={row.isActive ? 'Active' : 'Passive'} /> },
                { header: 'Son giriş', render: (row) => formatDateTime(row.lastLoginAtUtc) },
                {
                  header: 'Şifre',
                  render: (row) => (
                    <button
                      type="button"
                      className="small"
                      disabled={!row.isActive || resetCommand.busy}
                      onClick={() => resetPassword(row)}
                    >
                      Sıfırla
                    </button>
                  ),
                },
              ]}
            />
          )}
        </Card>

        <Card title="Şubeler">
          {branches.loading ? (
            <Spinner />
          ) : (
            <DataTable
              rows={branches.data ?? []}
              rowKey={(row) => row.branchId}
              columns={[
                { header: 'Kod', render: (row) => <span className="mono">{row.code}</span> },
                { header: 'Şube', render: (row) => row.name },
                { header: 'Şehir', render: (row) => row.city },
                { header: 'Personel', align: 'right', render: (row) => row.userCount },
              ]}
            />
          )}
        </Card>
      </div>

      <NewUserCard roles={ROLES} branches={branches.data ?? []} onCreated={users.reload} />
    </>
  );
}

function NewUserCard({
  roles,
  branches,
  onCreated,
}: {
  roles: Role[];
  branches: BranchListItem[];
  onCreated: () => void;
}) {
  const command = useCommand();
  const [form, setForm] = useState({
    userName: '',
    email: '',
    fullName: '',
    password: '',
    role: 'Teller' as Role,
    branchId: '',
  });

  async function submit(event: React.FormEvent) {
    event.preventDefault();

    const result = await command.run(
      () =>
        api.post<{ userId: string }>('/identity/users', {
          ...form,
          branchId: form.role === 'Admin' ? null : form.branchId || null,
        }),
      'Kullanıcı oluşturuldu.',
    );

    if (result) {
      setForm({ userName: '', email: '', fullName: '', password: '', role: 'Teller', branchId: '' });
      onCreated();
    }
  }

  return (
    <Card title="Yeni kullanıcı" subtitle="Admin dışındaki tüm roller bir şubeye bağlı olmak zorundadır.">
      {command.error && <Alert tone="danger">{command.error}</Alert>}
      {command.success && <Alert tone="success">{command.success}</Alert>}

      <form onSubmit={submit}>
        <div className="grid grid--2">
          <div>
            <Field label="Kullanıcı adı">
              <input value={form.userName} onChange={(e) => setForm({ ...form, userName: e.target.value })} required minLength={3} />
            </Field>
            <Field label="E-posta">
              <input type="email" value={form.email} onChange={(e) => setForm({ ...form, email: e.target.value })} required />
            </Field>
            <Field label="Ad soyad">
              <input value={form.fullName} onChange={(e) => setForm({ ...form, fullName: e.target.value })} required />
            </Field>
          </div>
          <div>
            <Field label="Şifre" hint="En az 8 karakter.">
              <input
                type="password"
                value={form.password}
                onChange={(e) => setForm({ ...form, password: e.target.value })}
                required
                minLength={8}
              />
            </Field>
            <Field label="Rol">
              <select value={form.role} onChange={(e) => setForm({ ...form, role: e.target.value as Role })}>
                {roles.map((role) => (
                  <option key={role} value={role}>
                    {role}
                  </option>
                ))}
              </select>
            </Field>
            <Field label="Şube">
              <select
                value={form.branchId}
                onChange={(e) => setForm({ ...form, branchId: e.target.value })}
                disabled={form.role === 'Admin'}
                required={form.role !== 'Admin'}
              >
                <option value="">Seçiniz...</option>
                {branches.map((branch) => (
                  <option key={branch.branchId} value={branch.branchId}>
                    {branch.code} — {branch.name}
                  </option>
                ))}
              </select>
            </Field>
          </div>
        </div>

        <button type="submit" disabled={command.busy}>
          {command.busy ? 'Oluşturuluyor...' : 'Kullanıcı oluştur'}
        </button>
      </form>
    </Card>
  );
}
