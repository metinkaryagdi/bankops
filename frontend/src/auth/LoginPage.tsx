import { useState } from 'react';
import { useAuth } from './AuthContext';
import { Alert, Field } from '../components/ui';

/** Demo kullanicilari — hepsi ayni sifreyi kullanir (bkz. DemoSeedIds). */
const DEMO_USERS = [
  { userName: 'gise.kadikoy', role: 'Teller — Kadikoy' },
  { userName: 'kredi.kadikoy', role: 'LoanOfficer — Kadikoy' },
  { userName: 'mudur.kadikoy', role: 'BranchManager — Kadikoy' },
  { userName: 'uyum', role: 'ComplianceOfficer' },
  { userName: 'uyum.kidemli', role: 'ComplianceOfficer (2.)' },
  { userName: 'operasyon', role: 'BackOffice' },
  { userName: 'admin', role: 'Admin' },
] as const;

const DEMO_PASSWORD = 'BankOps!2025';

export function LoginPage() {
  const { login, loading, error } = useAuth();
  const [userName, setUserName] = useState('');
  const [password, setPassword] = useState('');

  async function submit(event: React.FormEvent) {
    event.preventDefault();
    try {
      await login(userName.trim(), password);
    } catch {
      // Hata mesaji AuthContext'te tutuluyor.
    }
  }

  function quickLogin(name: string) {
    setUserName(name);
    setPassword(DEMO_PASSWORD);
    void login(name, DEMO_PASSWORD).catch(() => undefined);
  }

  return (
    <div className="login">
      <div className="login__panel">
        <h1 className="login__title">BankOps</h1>
        <p className="login__subtitle">Banka Operasyon Konsolu — ic sistem</p>

        {error && <Alert tone="danger">{error}</Alert>}

        <form onSubmit={submit}>
          <Field label="Kullanici adi">
            <input
              value={userName}
              onChange={(e) => setUserName(e.target.value)}
              autoComplete="username"
              autoFocus
              required
            />
          </Field>

          <Field label="Sifre">
            <input
              type="password"
              value={password}
              onChange={(e) => setPassword(e.target.value)}
              autoComplete="current-password"
              required
            />
          </Field>

          <button type="submit" disabled={loading} style={{ width: '100%' }}>
            {loading ? 'Giris yapiliyor...' : 'Giris yap'}
          </button>
        </form>

        <div className="demo-users">
          <p className="demo-users__title">Demo kullanicilari (sifre: {DEMO_PASSWORD})</p>
          <div className="demo-users__grid">
            {DEMO_USERS.map((user) => (
              <button
                key={user.userName}
                type="button"
                className="demo-user"
                disabled={loading}
                onClick={() => quickLogin(user.userName)}
              >
                {user.userName}
                <span className="demo-user__role">{user.role}</span>
              </button>
            ))}
          </div>
        </div>
      </div>
    </div>
  );
}
