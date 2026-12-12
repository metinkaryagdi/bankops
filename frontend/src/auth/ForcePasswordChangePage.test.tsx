import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { ForcePasswordChangePage } from './ForcePasswordChangePage';
import { AuthProvider } from './AuthContext';
import { getRefreshToken, getToken, setRefreshToken, setToken } from '../api/client';
import { problemDetails, stubFetchRoutes } from '../test/setup';

/**
 * Admin sifre sifirladiktan sonra gosterilen zorunlu degisim ekrani.
 * <p>
 * ProfilePage ile AYNI uca (`/auth/change-password`) konusur; burada dogrulanan sey bu
 * ekranin KENDINE ozgu davranisidir: gecici sifre alaniyla ayni sozlesmeyi kullanmasi ve
 * basari sonrasi kullaniciyi giris ekranina donduren yolu sunmasi.
 * </p>
 */
function renderPage() {
  return render(
    <AuthProvider>
      <ForcePasswordChangePage />
    </AuthProvider>,
  );
}

async function fill(current: string, next: string, confirm: string) {
  const user = userEvent.setup();

  await user.type(screen.getByPlaceholderText('Geçici şifreniz'), current);
  await user.type(screen.getByPlaceholderText('Yeni şifre'), next);
  await user.type(screen.getByPlaceholderText('Yeni şifre tekrar'), confirm);
  await user.click(screen.getByRole('button', { name: 'Şifreyi kaydet' }));
}

describe('ForcePasswordChangePage — sunucuya gitmemesi gereken istekler', () => {
  it('yeni şifre ile tekrarı uyuşmuyorsa istek gönderilmez', async () => {
    const { calls } = stubFetchRoutes({ '/auth/change-password': { status: 200, body: {} } });

    renderPage();
    await fill('GeciciSifre!1', 'YeniSifre!2026', 'YeniSifre!2027');

    expect(screen.getByText('Yeni şifre ile tekrarı aynı değil.')).toBeInTheDocument();
    expect(calls.some((c) => c.url.includes('/auth/change-password'))).toBe(false);
  });

  it('kısa şifre sunucuya hiç gitmez', async () => {
    const { calls } = stubFetchRoutes({ '/auth/change-password': { status: 200, body: {} } });

    renderPage();
    await fill('GeciciSifre!1', 'kısa', 'kısa');

    expect(screen.getByText(/en az 10 karakter/)).toBeInTheDocument();
    expect(calls.some((c) => c.url.includes('/auth/change-password'))).toBe(false);
  });
});

describe('ForcePasswordChangePage — sunucu yanıtı', () => {
  it('başarılı değişimde giriş ekranına dönüş sunulur ve biletler bırakılır', async () => {
    setToken('gecici-access');
    setRefreshToken('gecici-refresh');

    stubFetchRoutes({
      '/auth/change-password': { status: 200, body: { revokedSessionCount: 1 } },
    });

    renderPage();
    await fill('GeciciSifre!1', 'YeniSifre!2026', 'YeniSifre!2026');

    expect(await screen.findByText('Şifre güncellendi')).toBeInTheDocument();

    await userEvent.setup().click(screen.getByRole('button', { name: 'Giriş ekranına dön' }));

    // Zorunlu degisim akisi da AYNI kurala tabidir: sunucu tum biletleri dusurdu,
    // istemci elinde calismayan bir bilet birakmamali.
    expect(getToken()).toBeNull();
    expect(getRefreshToken()).toBeNull();
  });

  it('geçici şifre yanlışsa hata kodu ile gösterilir', async () => {
    stubFetchRoutes({
      '/auth/change-password': {
        status: 403,
        body: problemDetails(403, 'identity.password.current_mismatch', 'Mevcut şifre hatalı.'),
      },
    });

    renderPage();
    await fill('yanlis-gecici-sifre', 'YeniSifre!2026', 'YeniSifre!2026');

    expect(
      await screen.findByText(/Mevcut şifre hatalı\. \(identity\.password\.current_mismatch\)/),
    ).toBeInTheDocument();
    expect(screen.queryByText('Şifre güncellendi')).not.toBeInTheDocument();
  });
});
