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
      setLocalError('Yeni şifre ile tekrarı aynı değil.');
      return;
    }

    if (newPassword.length < MIN_PASSWORD_LENGTH) {
      setLocalError(`Yeni şifre en az ${MIN_PASSWORD_LENGTH} karakter olmalıdır.`);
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
          <h1 className="login__title">Şifre güncellendi</h1>
          <Alert tone="success" title="İşlem tamamlandı">
            Yeni şifreniz kaydedildi. Devam etmek için yeniden giriş yapın.
          </Alert>
          <button type="button" style={{ width: '100%' }} onClick={endSessionAfterPasswordChange}>
            Giriş ekranına dön
          </button>
        </div>
      </div>
    );
  }

  return (
    <div className="login">
      <div className="login__panel">
        <h1 className="login__title">Şifreni değiştir</h1>
        <p className="login__subtitle">
          {user?.fullName ?? user?.userName} — hesabının şifresi bir yönetici tarafından
          sıfırlandı. Devam edebilmek için önce kendi şifreni koymalısın.
        </p>

        {localError && <Alert tone="danger">{localError}</Alert>}
        {command.error && <Alert tone="danger">{command.error}</Alert>}

        <form onSubmit={submit}>
          <Field label="Geçici şifre" hint="Yöneticinin sana ilettiği geçici şifre.">
            <input
              type="password"
              placeholder="Geçici şifreniz"
              autoComplete="current-password"
              value={currentPassword}
              onChange={(e) => setCurrentPassword(e.target.value)}
              autoFocus
              required
            />
          </Field>

          <Field label="Yeni şifre" hint={`En az ${MIN_PASSWORD_LENGTH} karakter.`}>
            <input
              type="password"
              placeholder="Yeni şifre"
              autoComplete="new-password"
              value={newPassword}
              onChange={(e) => setNewPassword(e.target.value)}
              required
            />
          </Field>

          <Field label="Yeni şifre (tekrar)">
            <input
              type="password"
              placeholder="Yeni şifre tekrar"
              autoComplete="new-password"
              value={confirmPassword}
              onChange={(e) => setConfirmPassword(e.target.value)}
              required
            />
          </Field>

          <button type="submit" disabled={command.busy} style={{ width: '100%' }}>
            {command.busy ? 'Kaydediliyor...' : 'Şifreyi kaydet'}
          </button>
        </form>
      </div>
    </div>
  );
}
