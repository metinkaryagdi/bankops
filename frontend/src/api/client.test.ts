import { describe, expect, it, vi } from 'vitest';
import {
  ApiError,
  api,
  getRefreshToken,
  getToken,
  setRefreshToken,
  setToken,
  UNAUTHORIZED_EVENT,
} from './client';
import { problemDetails, stubFetch, stubFetchRoutes } from '../test/setup';

/**
 * Backend'in hata sozlesmesi: her hata `ProblemDetails` doner ve SABIT bir `errorCode`
 * tasir. Frontend mesaj metnine gore degil koda gore davranir; bu testlerin korudugu sey
 * tam olarak o sozlesmedir.
 */
/** Istegin patlamasini bekler ve hatayi `ApiError` olarak dondurur. */
async function failing(promise: Promise<unknown>): Promise<ApiError> {
  try {
    await promise;
    throw new Error('Istek basarisiz olmaliydi ama basarili dondu.');
  } catch (caught) {
    expect(caught).toBeInstanceOf(ApiError);
    return caught as ApiError;
  }
}

describe('ApiError sozlesmesi', () => {
  it('ProblemDetails icindeki errorCode alanini okur', async () => {
    stubFetch({ status: 422, body: problemDetails(422, 'ledger.insufficient_funds', 'Bakiye yetersiz.') });

    const error = await failing(api.post('/ledger/transactions/withdraw', { amount: 1 }));

    expect(error.status).toBe(422);
    expect(error.code).toBe('ledger.insufficient_funds');
    expect(error.message).toBe('Bakiye yetersiz.');
    expect(error.problem.correlationId).toBe('0HN9TEST');
  });

  it('errorCode yoksa title alanina duser', async () => {
    stubFetch({ status: 500, body: { status: 500, title: 'Internal Server Error', detail: 'patladi' } });

    const error = await failing(api.get('/ledger/accounts'));

    expect(error.code).toBe('Internal Server Error');
  });

  it('govdesiz hata yanitinda bile ApiError uretir', async () => {
    stubFetch({ status: 503 });

    const error = await failing(api.get('/ledger/accounts'));

    expect(error.status).toBe(503);
    expect(error.code).toBe('error');
  });

  it('403 gorevler ayriligi kodunu oldugu gibi tasir', async () => {
    stubFetch({
      status: 403,
      body: problemDetails(403, 'approval.segregation_of_duties', 'Kendi talebinizi onaylayamazsiniz.'),
    });

    const error = await failing(api.post('/approvals/1/approve'));

    expect(error.code).toBe('approval.segregation_of_duties');
    expect(error.isUnauthorized).toBe(false);
  });
});

describe('istek kurulumu', () => {
  it('token varsa Authorization basligi eklenir', async () => {
    setToken('jwt-123');
    const { calls } = stubFetch({ status: 200, body: [] });

    await api.get('/ledger/accounts');

    const headers = new Headers(calls[0].init.headers);
    expect(calls[0].url).toBe('/api/v1/ledger/accounts');
    expect(headers.get('Authorization')).toBe('Bearer jwt-123');
    expect(headers.get('Content-Type')).toBeNull();
  });

  it('govde varsa Content-Type eklenir', async () => {
    const { calls } = stubFetch({ status: 200, body: {} });

    await api.post('/ledger/transactions/deposit', { amount: 100 });

    const headers = new Headers(calls[0].init.headers);
    expect(headers.get('Content-Type')).toBe('application/json');
    expect(calls[0].init.body).toBe(JSON.stringify({ amount: 100 }));
  });

  it('204 yanitinda govde ayristirmaya calisilmaz', async () => {
    stubFetch({ status: 204 });

    await expect(api.post('/approvals/1/withdraw', { comment: 'vazgectim' })).resolves.toBeUndefined();
  });
});

describe('401 davranisi', () => {
  it('oturum dusunce token temizlenir ve olay yayinlanir', async () => {
    setToken('suresi-dolmus');

    let notified = 0;
    window.addEventListener(UNAUTHORIZED_EVENT, () => {
      notified += 1;
    });

    stubFetch({ status: 401, body: problemDetails(401, 'identity.unauthorized', 'Oturum suresi doldu.') });

    const error = await failing(api.get('/approvals/pending'));

    expect(error.isUnauthorized).toBe(true);

    // Kritik: gecersiz token localStorage'da kalirsa kullanici her ekranda 401 alan
    // bozuk bir sayfada asili kalir.
    expect(getToken()).toBeNull();
    expect(notified).toBe(1);
  });

  it('token zaten yokken bosuna olay yayinlanmaz', async () => {
    let notified = 0;
    window.addEventListener(UNAUTHORIZED_EVENT, () => {
      notified += 1;
    });

    stubFetch({ status: 401, body: problemDetails(401, 'identity.invalid_credentials', 'Hatali sifre.') });

    await api.post('/auth/login', { userName: 'gise', password: 'yanlis' }).catch(() => undefined);

    // Basarisiz GIRIS denemesi bir oturum dususu degildir; giris ekrani kendi hatasini gosterir.
    expect(notified).toBe(0);
  });
});

/**
 * Sessiz yenileme.
 * <p>
 * Access token 15 dakika yasar; kullanicinin bunu HISSETMEMESI gerekir. Dogrulanan
 * sozlesme: 401 alan bir istek once yenilemeyi dener, basarili olursa ORIJINAL istegi
 * tekrarlar ve oturum dusme olayi HIC yayinlanmaz. Yenileme de basarisiz olursa
 * eski davranisa donulur.
 * </p>
 */
describe('sessiz yenileme', () => {
  const newSession = {
    accessToken: 'yeni-access-token',
    refreshToken: 'yeni-refresh-token',
  };

  it('401 alan istek yenilenip TEKRARLANIR, oturum dusmez', async () => {
    setToken('suresi-dolmus');
    setRefreshToken('gecerli-bilet');

    let notified = 0;
    window.addEventListener(UNAUTHORIZED_EVENT, () => {
      notified += 1;
    });

    // 1) ilk istek 401, 2) yenileme basarili, 3) tekrar basarili.
    const { calls } = stubFetch(
      { status: 401, body: problemDetails(401, 'identity.unauthorized', 'Token suresi doldu.') },
      { status: 200, body: newSession },
      { status: 200, body: [{ approvalRequestId: '1' }] },
    );

    const result = await api.get<{ approvalRequestId: string }[]>('/approvals/pending');

    expect(result).toEqual([{ approvalRequestId: '1' }]);
    expect(calls.map((c) => c.url)).toEqual([
      '/api/v1/approvals/pending',
      '/api/v1/auth/refresh',
      '/api/v1/approvals/pending',
    ]);

    // Yeni biletler saklandi ve tekrar denenen istek YENI token'i tasidi.
    expect(getToken()).toBe(newSession.accessToken);
    expect(getRefreshToken()).toBe(newSession.refreshToken);
    expect(new Headers(calls[2].init.headers).get('Authorization')).toBe(
      `Bearer ${newSession.accessToken}`,
    );

    // En onemlisi: kullanici giris ekranina DUSMEDI.
    expect(notified).toBe(0);
  });

  it('yenileme de basarisizsa oturum dusurulur', async () => {
    setToken('suresi-dolmus');
    setRefreshToken('suresi-dolmus-bilet');

    let notified = 0;
    window.addEventListener(UNAUTHORIZED_EVENT, () => {
      notified += 1;
    });

    stubFetchRoutes({
      '/auth/refresh': {
        status: 403,
        body: problemDetails(403, 'identity.refresh_token.invalid', 'Bilet gecersiz.'),
      },
      '/approvals/pending': {
        status: 401,
        body: problemDetails(401, 'identity.unauthorized', 'Token suresi doldu.'),
      },
    });

    const error = await failing(api.get('/approvals/pending'));

    expect(error.isUnauthorized).toBe(true);
    expect(getToken()).toBeNull();
    expect(getRefreshToken()).toBeNull();
    expect(notified).toBe(1);
  });

  it('bilet yokken yenileme denenmez', async () => {
    setToken('suresi-dolmus');

    const { calls } = stubFetch({
      status: 401,
      body: problemDetails(401, 'identity.unauthorized', 'Token suresi doldu.'),
    });

    await failing(api.get('/approvals/pending'));

    expect(calls.map((c) => c.url)).toEqual(['/api/v1/approvals/pending']);
  });

  it('es zamanli 401 alan istekler TEK bir yenileme yapar', async () => {
    setToken('suresi-dolmus');
    setRefreshToken('gecerli-bilet');

    let refreshCalls = 0;

    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);

      if (url.includes('/auth/refresh')) {
        refreshCalls += 1;
        setToken(newSession.accessToken);
        return {
          ok: true,
          status: 200,
          statusText: 'OK',
          text: async () => JSON.stringify(newSession),
        } as Response;
      }

      // Eski token ile gelen istek 401, yeni token ile gelen 200.
      const expired = getToken() === 'suresi-dolmus';

      return {
        ok: !expired,
        status: expired ? 401 : 200,
        statusText: expired ? 'HTTP 401' : 'OK',
        text: async () =>
          JSON.stringify(expired ? problemDetails(401, 'identity.unauthorized', 'doldu') : []),
      } as Response;
    });

    vi.stubGlobal('fetch', fetchMock);

    await Promise.all([
      api.get('/approvals/pending'),
      api.get('/approvals/history'),
      api.get('/approvals/rules'),
    ]);

    // KRITIK: her istek kendi yenilemesini baslatsaydi rotasyon yuzunden yarisi kaybeder
    // ve sunucu bunu YENIDEN KULLANIM saldirisi sayip tum biletleri dusururdu.
    expect(refreshCalls).toBe(1);
  });
});

describe('429 davranisi', () => {
  it('hiz sinirinda oturum DUSURULMEZ, yalnizca istek reddedilir', async () => {
    setToken('gecerli-token');

    let notified = 0;
    window.addEventListener(UNAUTHORIZED_EVENT, () => {
      notified += 1;
    });

    stubFetch({
      status: 429,
      body: problemDetails(429, 'api.rate_limit.exceeded', 'Cok fazla istek gonderildi. 60 saniye sonra tekrar deneyin.'),
    });

    const error = await failing(api.post('/ledger/transactions/deposit', {}));

    expect(error.isRateLimited).toBe(true);
    expect(error.code).toBe('api.rate_limit.exceeded');

    // Kritik: 429 bir yetki sorunu DEGILDIR. Token'i temizlemek, kullaniciyi bir hiz
    // siniri yuzunden giris ekranina atardi.
    expect(getToken()).toBe('gecerli-token');
    expect(notified).toBe(0);
  });
});

describe('token deposu', () => {
  it('null verildiginde anahtar silinir', () => {
    setToken('abc');
    expect(getToken()).toBe('abc');

    setToken(null);
    expect(getToken()).toBeNull();
  });
});
