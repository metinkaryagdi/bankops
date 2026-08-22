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

    setDone(result.revokedSessionCount);
    setCurrentPassword('');
    setNewPassword('');
    setConfirmPassword('');
  }

  if (done !== null) {
    return (
      <Card title="Sifre degistirildi">
        <Alert tone="success" title="Islem tamamlandi">
          Sifreniz guncellendi ve <strong>{done}</strong> acik oturum bileti dusuruldu.
          Devam etmek icin yeni sifrenizle tekrar giris yapin.
        </Alert>

        <p className="empty">
          Sifre degisiminin en yaygin sebebi &quot;birisi erisiyor olabilir&quot; endisesidir;
          acik oturumlari birakmak islemi anlamsiz kilardi. Bu yuzden <strong>kendi
          oturumunuz dahil</strong> tum biletler dusurulur.
        </p>

        <button type="button" onClick={endSessionAfterPasswordChange}>
          Giris ekranina don
        </button>
      </Card>
    );
  }

  return (
    <Card
      title="Sifre degistir"
      subtitle={`${user?.fullName ?? ''} · ${user?.userName ?? ''}`}
    >
      {localError && <Alert tone="danger">{localError}</Alert>}
      {command.error && <Alert tone="danger">{command.error}</Alert>}

      <form onSubmit={submit} className="form">
        <Field label="Mevcut sifre" hint="Acik birakilmis bir oturumun hesabi ele gecirmesini engelleyen tek kontrol budur.">
          <input
            type="password"
            placeholder="Mevcut sifreniz"
            autoComplete="current-password"
            value={currentPassword}
            onChange={(e) => setCurrentPassword(e.target.value)}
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

        <button type="submit" disabled={command.busy}>
          {command.busy ? 'Degistiriliyor...' : 'Sifreyi degistir'}
        </button>
      </form>

      <p className="empty" style={{ marginTop: 18 }}>
        Sifre degistirdiginizde <strong>tum acik oturumlariniz</strong> (bu oturum dahil)
        dusurulur ve yeniden giris yapmaniz gerekir.
      </p>
    </Card>
  );
}
