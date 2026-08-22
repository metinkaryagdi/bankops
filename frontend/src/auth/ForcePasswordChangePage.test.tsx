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

  await user.type(screen.getByPlaceholderText('Gecici sifreniz'), current);
  await user.type(screen.getByPlaceholderText('Yeni sifre'), next);
  await user.type(screen.getByPlaceholderText('Yeni sifre tekrar'), confirm);
  await user.click(screen.getByRole('button', { name: 'Sifreyi kaydet' }));
}

describe('ForcePasswordChangePage — sunucuya gitmemesi gereken istekler', () => {
  it('yeni sifre ile tekrari uyusmuyorsa istek gonderilmez', async () => {
    const { calls } = stubFetchRoutes({ '/auth/change-password': { status: 200, body: {} } });

    renderPage();
    await fill('GeciciSifre!1', 'YeniSifre!2026', 'YeniSifre!2027');

    expect(screen.getByText('Yeni sifre ile tekrari ayni degil.')).toBeInTheDocument();
    expect(calls.some((c) => c.url.includes('/auth/change-password'))).toBe(false);
  });

  it('kisa sifre sunucuya hic gitmez', async () => {
    const { calls } = stubFetchRoutes({ '/auth/change-password': { status: 200, body: {} } });

    renderPage();
    await fill('GeciciSifre!1', 'kisa', 'kisa');

    expect(screen.getByText(/en az 10 karakter/)).toBeInTheDocument();
    expect(calls.some((c) => c.url.includes('/auth/change-password'))).toBe(false);
  });
});

describe('ForcePasswordChangePage — sunucu yaniti', () => {
  it('basarili degisimde giris ekranina donus sunulur ve biletler birakilir', async () => {
    setToken('gecici-access');
    setRefreshToken('gecici-refresh');

    stubFetchRoutes({
      '/auth/change-password': { status: 200, body: { revokedSessionCount: 1 } },
    });

    renderPage();
    await fill('GeciciSifre!1', 'YeniSifre!2026', 'YeniSifre!2026');

    expect(await screen.findByText('Sifre guncellendi')).toBeInTheDocument();

    await userEvent.setup().click(screen.getByRole('button', { name: 'Giris ekranina don' }));

    // Zorunlu degisim akisi da AYNI kurala tabidir: sunucu tum biletleri dusurdu,
    // istemci elinde calismayan bir bilet birakmamali.
    expect(getToken()).toBeNull();
    expect(getRefreshToken()).toBeNull();
  });

  it('gecici sifre yanlissa hata kodu ile gosterilir', async () => {
    stubFetchRoutes({
      '/auth/change-password': {
        status: 403,
        body: problemDetails(403, 'identity.password.current_mismatch', 'Mevcut sifre hatali.'),
      },
    });

    renderPage();
    await fill('yanlis-gecici-sifre', 'YeniSifre!2026', 'YeniSifre!2026');

    expect(
      await screen.findByText(/Mevcut sifre hatali\. \(identity\.password\.current_mismatch\)/),
    ).toBeInTheDocument();
    expect(screen.queryByText('Sifre guncellendi')).not.toBeInTheDocument();
  });
});
