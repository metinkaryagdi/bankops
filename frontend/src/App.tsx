import { Navigate, Route, Routes } from 'react-router-dom';
import { useAuth } from './auth/AuthContext';
import { ForcePasswordChangePage } from './auth/ForcePasswordChangePage';
import { LoginPage } from './auth/LoginPage';
import { Layout } from './components/Layout';
import { Alert, Card, Spinner } from './components/ui';
import { AccountsPage } from './pages/AccountsPage';
import { AdminPage } from './pages/AdminPage';
import { ApprovalsPage } from './pages/ApprovalsPage';
import { AuditPage } from './pages/AuditPage';
import { CompliancePage } from './pages/CompliancePage';
import { LoansPage } from './pages/LoansPage';
import { OperationsPage } from './pages/OperationsPage';
import { OutboxPage } from './pages/OutboxPage';
import { ProfilePage } from './pages/ProfilePage';
import { TellerPage } from './pages/TellerPage';
import type { Role } from './api/types';

/** Rolun giris yaptiginda gorecegi varsayilan sayfa. */
const HOME_BY_ROLE: Record<Role, string> = {
  Teller: '/teller',
  LoanOfficer: '/loans',
  BranchManager: '/approvals',
  ComplianceOfficer: '/compliance',
  BackOffice: '/operations',
  Admin: '/admin',
};

export function App() {
  const { user, loading } = useAuth();

  if (loading) {
    return (
      <div className="login">
        <Spinner label="Oturum dogrulaniyor..." />
      </div>
    );
  }

  if (!user) return <LoginPage />;

  // Admin sifreyi sifirladiysa kullanici KENDI sifresini koyana kadar baska hicbir
  // ekrana birakilmaz — normal Routes'un YERINE gecer, iceri gizlenmez.
  if (user.mustChangePassword) return <ForcePasswordChangePage />;

  return (
    <Routes>
      <Route element={<Layout />}>
        <Route index element={<Navigate to={HOME_BY_ROLE[user.role]} replace />} />
        <Route path="/teller" element={<RequireRole roles={['Teller', 'BranchManager', 'Admin']}><TellerPage /></RequireRole>} />
        <Route path="/accounts" element={<AccountsPage />} />
        <Route path="/loans" element={<RequireRole roles={['LoanOfficer', 'BranchManager', 'Admin']}><LoansPage /></RequireRole>} />
        <Route path="/approvals" element={<RequireRole roles={['BranchManager', 'ComplianceOfficer', 'Admin']}><ApprovalsPage /></RequireRole>} />
        <Route path="/compliance" element={<RequireRole roles={['ComplianceOfficer', 'Admin']}><CompliancePage /></RequireRole>} />
        <Route path="/operations" element={<RequireRole roles={['BackOffice', 'Admin']}><OperationsPage /></RequireRole>} />
        <Route path="/outbox" element={<RequireRole roles={['BackOffice', 'Admin']}><OutboxPage /></RequireRole>} />
        <Route path="/audit" element={<AuditPage />} />
        <Route path="/profile" element={<ProfilePage />} />
        <Route path="/admin" element={<RequireRole roles={['Admin']}><AdminPage /></RequireRole>} />
        <Route path="*" element={<Navigate to={HOME_BY_ROLE[user.role]} replace />} />
      </Route>
    </Routes>
  );
}

/**
 * Rol kontrolu — SADECE kullanici deneyimi icindir.
 * Gercek yetkilendirme sunucudaki policy'lerdedir; bu bileseni kaldirmak
 * kullaniciya yeni bir yetki KAZANDIRMAZ, yalnizca 403 goruntusu uretir.
 */
function RequireRole({ roles, children }: { roles: Role[]; children: React.ReactNode }) {
  const { user } = useAuth();

  if (!user) return null;

  if (!roles.includes(user.role)) {
    return (
      <Card title="Yetkisiz erisim">
        <Alert tone="warning">
          Bu ekran <strong>{roles.join(', ')}</strong> rolleri icindir. Sizin rolunuz:{' '}
          <strong>{user.role}</strong>.
        </Alert>
      </Card>
    );
  }

  return <>{children}</>;
}
