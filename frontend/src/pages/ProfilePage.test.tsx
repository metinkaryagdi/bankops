import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { ProfilePage } from './ProfilePage';
import { AuthProvider } from '../auth/AuthContext';
import { getRefreshToken, getToken, setRefreshToken, setToken } from '../api/client';
import { problemDetails, stubFetchRoutes } from '../test/setup';

/**
 * Sifre degistirme ekrani.
 * <p>
 * Dogrulanan sey form ayrintisi degil <b>sozlesme</b>: (1) sunucuya gitmesi anlamsiz
 * istekler hic gonderiliyor mu, (2) sunucunun bildirdigi "dusurulen oturum sayisi"
 * kullaniciya gosteriliyor mu, (3) sifre degisiminden sonra istemci elindeki
 * calismayan biletleri BIRAKIYOR mu?
 * </p>
 */
function renderPage() {
  return render(
    <AuthProvider>
      <ProfilePage />
    </AuthProvider>,
  );
}

async function fill(current: string, next: string, confirm: string) {
  const user = userEvent.setup();

  // `Field` ipucu metnini de <label> icine koydugu icin erisilebilir ad ikisinin
  // birlesimi olur; alanlar bu yuzden yer tutucuya gore secilir.
  await user.type(screen.getByPlaceholderText('Mevcut sifreniz'), current);
  await user.type(screen.getByPlaceholderText('Yeni sifre'), next);
  await user.type(screen.getByPlaceholderText('Yeni sifre tekrar'), confirm);
  await user.click(screen.getByRole('button', { name: 'Sifreyi degistir' }));
}

describe('ProfilePage — sunucuya gitmemesi gereken istekler', () => {
  it('yeni sifre ile tekrari uyusmuyorsa istek gonderilmez', async () => {
    const { calls } = stubFetchRoutes({ '/auth/change-password': { status: 200, body: {} } });

    renderPage();
    await fill('MevcutSifre!1', 'YeniSifre!2026', 'YeniSifre!2027');

    expect(screen.getByText('Yeni sifre ile tekrari ayni degil.')).toBeInTheDocument();
    expect(calls.some((c) => c.url.includes('/auth/change-password'))).toBe(false);
  });

  it('kisa sifre sunucuya hic gitmez', async () => {
    const { calls } = stubFetchRoutes({ '/auth/change-password': { status: 200, body: {} } });

    renderPage();
    await fill('MevcutSifre!1', 'kisa', 'kisa');

    expect(screen.getByText(/en az 10 karakter/)).toBeInTheDocument();
    expect(calls.some((c) => c.url.includes('/auth/change-password'))).toBe(false);
  });
});

describe('ProfilePage — sunucu yaniti', () => {
  it('basarili degisimde dusurulen oturum sayisi gosterilir', async () => {
    stubFetchRoutes({
      '/auth/change-password': { status: 200, body: { revokedSessionCount: 3 } },
    });

    renderPage();
    await fill('MevcutSifre!1', 'YeniSifre!2026', 'YeniSifre!2026');

    // Kullaniciya "kac oturum dustu" soylenir: sessizce yapmak, islemin gercekten
    // etki ettigine dair tek isareti gizlerdi.
    expect(await screen.findByText('Sifre degistirildi')).toBeInTheDocument();
    expect(screen.getByText('3')).toBeInTheDocument();
  });

  it('sifre degisiminden sonra istemci calismayan biletleri birakir', async () => {
    setToken('eski-access');
    setRefreshToken('eski-refresh');

    stubFetchRoutes({
      '/auth/change-password': { status: 200, body: { revokedSessionCount: 1 } },
    });

    renderPage();
    await fill('MevcutSifre!1', 'YeniSifre!2026', 'YeniSifre!2026');

    await userEvent.setup().click(await screen.findByRole('button', { name: 'Giris ekranina don' }));

    // Sunucu TUM biletleri dusurdu — kendi biletimiz dahil. Elde calismayan bir
    // biletle beklemek, ilk 401'de zaten giris ekranina dusmek demekti.
    expect(getToken()).toBeNull();
    expect(getRefreshToken()).toBeNull();
  });

  it('mevcut sifre yanlissa hata kodu ile gosterilir', async () => {
    stubFetchRoutes({
      '/auth/change-password': {
        status: 403,
        body: problemDetails(403, 'identity.password.current_mismatch', 'Mevcut sifre hatali.'),
      },
    });

    renderPage();
    await fill('yanlis-sifre', 'YeniSifre!2026', 'YeniSifre!2026');

    expect(
      await screen.findByText(/Mevcut sifre hatali\. \(identity\.password\.current_mismatch\)/),
    ).toBeInTheDocument();
    expect(screen.queryByText('Sifre degistirildi')).not.toBeInTheDocument();
  });
});
