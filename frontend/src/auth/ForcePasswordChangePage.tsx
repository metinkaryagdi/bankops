import { useState } from 'react';
import { api } from '../api/client';
import { useCommand } from '../api/useApi';
import { useAuth } from './AuthContext';
import type { ChangePasswordResponse } from '../api/types';
import { Alert, Field } from '../components/ui';

/** Sunucudaki `ChangePasswordCommandValidator` ile AYNI sayi. */
const MIN_PASSWORD_LENGTH = 10;

/**
 * Admin bir kullanicinin sifresini sifirladiginda gosterilen ZORUNLU ekran.
 * <p>
 * KARAR NOTU: Ayri bir sayfa — <c>ProfilePage</c>'in kendisi degil. Ikisi ayni uca
 * (<c>POST /auth/change-password</c>) konusur ama farkli baglamlardadir: bu ekran
 * <c>Layout</c>'un DISINDA render edilir (App.tsx, <c>user.mustChangePassword</c> true
 * iken normal Routes'un yerine gecer) — kullanici menuye, diger sayfalara ya da cikis
 * disinda hicbir yere ULASAMAZ. "Gecici sifreyle giris yaptin, once kendi sifreni koy"
 * mesaji da kendine ozgudur; ProfilePage'in "kapsam disi" karar notunu bozmadan
 * (bkz. ProfilePage.tsx) ayni backend sozlesmesini yeniden kullanir.
 * </p>
 */
export function ForcePasswordChangePage() {
  const { user, endSessionAfterPasswordChange } = useAuth();
  const command = useCommand();

  const [currentPassword, setCurrentPassword] = useState('');
  const [newPassword, setNewPassword] = useState('');
  const [confirmPassword, setConfirmPassword] = useState('');
  const [localError, setLocalError] = useState<string | null>(null);
  const [done, setDone] = useState(false);

  async function submit(event: React.FormEvent) {
    event.preventDefault();
    setLocalError(null);

    if (newPassword !== confirmPassword) {
      setLocalError('Yeni sifre ile tekrari ayni degil.');
      return;
    }

    if (newPassword.length < MIN_PASSWORD_LENGTH) {
      setLocalError(`Yeni sifre en az ${MIN_PASSWORD_LENGTH} karakter olmalidir.`);
      return;
    }

    const result = await command.run(() =>
      api.post<ChangePasswordResponse>('/auth/change-password', { currentPassword, newPassword }),
    );

    if (!result) return;
    setDone(true);
  }

  if (done) {
    return (
      <div className="login">
        <div className="login__panel">
          <h1 className="login__title">Sifre guncellendi</h1>
          <Alert tone="success" title="Islem tamamlandi">
            Yeni sifreniz kaydedildi. Devam etmek icin yeniden giris yapin.
          </Alert>
          <button type="button" style={{ width: '100%' }} onClick={endSessionAfterPasswordChange}>
            Giris ekranina don
          </button>
        </div>
      </div>
    );
  }

  return (
    <div className="login">
      <div className="login__panel">
        <h1 className="login__title">Sifreni degistir</h1>
        <p className="login__subtitle">
          {user?.fullName ?? user?.userName} — hesabinin sifresi bir yonetici tarafindan
          sifirlandi. Devam edebilmek icin once kendi sifreni koymalisin.
        </p>

        {localError && <Alert tone="danger">{localError}</Alert>}
        {command.error && <Alert tone="danger">{command.error}</Alert>}

        <form onSubmit={submit}>
          <Field label="Gecici sifre" hint="Yoneticinin sana ilettigi gecici sifre.">
            <input
              type="password"
              placeholder="Gecici sifreniz"
              autoComplete="current-password"
              value={currentPassword}
              onChange={(e) => setCurrentPassword(e.target.value)}
              autoFocus
              required
            />
          </Field>

          <Field label="Yeni sifre" hint={`En az ${MIN_PASSWORD_LENGTH} karakter.`}>
            <input
              type="password"
              placeholder="Yeni sifre"
              autoComplete="new-password"
              value={newPassword}
              onChange={(e) => setNewPassword(e.target.value)}
              required
            />
          </Field>

          <Field label="Yeni sifre (tekrar)">
            <input
              type="password"
              placeholder="Yeni sifre tekrar"
              autoComplete="new-password"
              value={confirmPassword}
              onChange={(e) => setConfirmPassword(e.target.value)}
              required
            />
          </Field>

          <button type="submit" disabled={command.busy} style={{ width: '100%' }}>
            {command.busy ? 'Kaydediliyor...' : 'Sifreyi kaydet'}
          </button>
        </form>
      </div>
    </div>
  );
}
