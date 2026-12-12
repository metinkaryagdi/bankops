import { useState } from 'react';
import { api } from '../api/client';
import { useCommand } from '../api/useApi';
import { useAuth } from '../auth/AuthContext';
import type { ChangePasswordResponse } from '../api/types';
import { Alert, Card, Field } from '../components/ui';

/** Sunucudaki `ChangePasswordCommandValidator` ile AYNI sayi — ikisi de degisirse birlikte degisir. */
const MIN_PASSWORD_LENGTH = 10;

/**
 * Hesap ekrani — sifre degistirme.
 * <p>
 * KARAR NOTU: Bu ekran her role aciktir; Admin'in BASKASININ sifresini sifirlamasi burada
 * YOKTUR — o ayri bir akistir (bkz. AdminPage "Sifirla" butonu -> gecici sifre + ilk
 * giriste zorunlu degisim) ve gorevler ayriligi acisindan kendi denetim izini uretir
 * (`Identity.PasswordReset`). Zorunlu degisim ekrani da (`ForcePasswordChangePage`) BU
 * sayfa degil, ayni backend ucunu (`/auth/change-password`) farkli bir baglamda kullanan
 * ayri bir bilesendir.
 * </p>
 */
export function ProfilePage() {
  const { user, endSessionAfterPasswordChange } = useAuth();
  const command = useCommand();

  const [currentPassword, setCurrentPassword] = useState('');
  const [newPassword, setNewPassword] = useState('');
  const [confirmPassword, setConfirmPassword] = useState('');
  const [localError, setLocalError] = useState<string | null>(null);
  const [done, setDone] = useState<number | null>(null);

  async function submit(event: React.FormEvent) {
    event.preventDefault();
    setLocalError(null);

    // Sunucuya hic gitmeyecek hatalar burada kesilir: iki alanin uyusmamasi bir
    // yazim hatasidir, sunucunun ogrenmesi gereken bir sey degil.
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

    setDone(result.revokedSessionCount);
    setCurrentPassword('');
    setNewPassword('');
    setConfirmPassword('');
  }

  if (done !== null) {
    return (
      <Card title="Şifre değiştirildi">
        <Alert tone="success" title="İşlem tamamlandı">
          Şifreniz güncellendi ve <strong>{done}</strong> açık oturum bileti düşürüldü.
          Devam etmek için yeni şifrenizle tekrar giriş yapın.
        </Alert>

        <p className="empty">
          Şifre değişiminin en yaygın sebebi &quot;birisi erişiyor olabilir&quot; endişesidir;
          açık oturumları bırakmak işlemi anlamsız kılardı. Bu yüzden <strong>kendi
          oturumunuz dahil</strong> tüm biletler düşürülür.
        </p>

        <button type="button" onClick={endSessionAfterPasswordChange}>
          Giriş ekranına dön
        </button>
      </Card>
    );
  }

  return (
    <Card
      title="Şifre değiştir"
      subtitle={`${user?.fullName ?? ''} · ${user?.userName ?? ''}`}
    >
      {localError && <Alert tone="danger">{localError}</Alert>}
      {command.error && <Alert tone="danger">{command.error}</Alert>}

      <form onSubmit={submit} className="form">
        <Field label="Mevcut şifre" hint="Açık bırakılmış bir oturumun hesabı ele geçirmesini engelleyen tek kontrol budur.">
          <input
            type="password"
            placeholder="Mevcut şifreniz"
            autoComplete="current-password"
            value={currentPassword}
            onChange={(e) => setCurrentPassword(e.target.value)}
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

        <button type="submit" disabled={command.busy}>
          {command.busy ? 'Değiştiriliyor...' : 'Şifreyi değiştir'}
        </button>
      </form>

      <p className="empty" style={{ marginTop: 18 }}>
        Şifre değiştirdiğinizde <strong>tüm açık oturumlarınız</strong> (bu oturum dahil)
        düşürülür ve yeniden giriş yapmanız gerekir.
      </p>
    </Card>
  );
}
