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
    throw new Error('İstek başarısız olmalıydı ama başarılı döndü.');
  } catch (caught) {
    expect(caught).toBeInstanceOf(ApiError);
    return caught as ApiError;
  }
}

describe('ApiError sözleşmesi', () => {
  it('ProblemDetails içindeki errorCode alanını okur', async () => {
    stubFetch({ status: 422, body: problemDetails(422, 'ledger.insufficient_funds', 'Bakiye yetersiz.') });

    const error = await failing(api.post('/ledger/transactions/withdraw', { amount: 1 }));

    expect(error.status).toBe(422);
    expect(error.code).toBe('ledger.insufficient_funds');
    expect(error.message).toBe('Bakiye yetersiz.');
    expect(error.problem.correlationId).toBe('0HN9TEST');
  });

  it('errorCode yoksa title alanına düşer', async () => {
    stubFetch({ status: 500, body: { status: 500, title: 'Internal Server Error', detail: 'patladı' } });

    const error = await failing(api.get('/ledger/accounts'));

    expect(error.code).toBe('Internal Server Error');
  });

  it('gövdesiz hata yanıtında bile ApiError üretir', async () => {
    stubFetch({ status: 503 });

    const error = await failing(api.get('/ledger/accounts'));

    expect(error.status).toBe(503);
    expect(error.code).toBe('error');
  });

  it('403 görevler ayrılığı kodunu olduğu gibi taşır', async () => {
    stubFetch({
      status: 403,
      body: problemDetails(403, 'approval.segregation_of_duties', 'Kendi talebinizi onaylayamazsınız.'),
    });

    const error = await failing(api.post('/approvals/1/approve'));

    expect(error.code).toBe('approval.segregation_of_duties');
    expect(error.isUnauthorized).toBe(false);
  });
});

describe('istek kurulumu', () => {
  it('token varsa Authorization başlığı eklenir', async () => {
    setToken('jwt-123');
    const { calls } = stubFetch({ status: 200, body: [] });

    await api.get('/ledger/accounts');

    const headers = new Headers(calls[0].init.headers);
    expect(calls[0].url).toBe('/api/v1/ledger/accounts');
    expect(headers.get('Authorization')).toBe('Bearer jwt-123');
    expect(headers.get('Content-Type')).toBeNull();
  });

  it('gövde varsa Content-Type eklenir', async () => {
    const { calls } = stubFetch({ status: 200, body: {} });

    await api.post('/ledger/transactions/deposit', { amount: 100 });

    const headers = new Headers(calls[0].init.headers);
    expect(headers.get('Content-Type')).toBe('application/json');
    expect(calls[0].init.body).toBe(JSON.stringify({ amount: 100 }));
  });

  it('204 yanıtında gövde ayrıştırmaya çalışılmaz', async () => {
    stubFetch({ status: 204 });

    await expect(api.post('/approvals/1/withdraw', { comment: 'vazgeçtim' })).resolves.toBeUndefined();
  });
});

describe('401 davranışı', () => {
  it('oturum düşünce token temizlenir ve olay yayınlanır', async () => {
    setToken('suresi-dolmus');

    let notified = 0;
    window.addEventListener(UNAUTHORIZED_EVENT, () => {
      notified += 1;
    });

    stubFetch({ status: 401, body: problemDetails(401, 'identity.unauthorized', 'Oturum süresi doldu.') });

    const error = await failing(api.get('/approvals/pending'));

    expect(error.isUnauthorized).toBe(true);

    // Kritik: gecersiz token localStorage'da kalirsa kullanici her ekranda 401 alan
    // bozuk bir sayfada asili kalir.
    expect(getToken()).toBeNull();
    expect(notified).toBe(1);
  });

  it('token zaten yokken boşuna olay yayınlanmaz', async () => {
    let notified = 0;
    window.addEventListener(UNAUTHORIZED_EVENT, () => {
      notified += 1;
    });

    stubFetch({ status: 401, body: problemDetails(401, 'identity.invalid_credentials', 'Hatalı şifre.') });

    await api.post('/auth/login', { userName: 'gişe', password: 'yanlış' }).catch(() => undefined);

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

  it('401 alan istek yenilenip TEKRARLANIR, oturum düşmez', async () => {
    setToken('suresi-dolmus');
    setRefreshToken('gecerli-bilet');

    let notified = 0;
    window.addEventListener(UNAUTHORIZED_EVENT, () => {
      notified += 1;
    });

    // 1) ilk istek 401, 2) yenileme basarili, 3) tekrar basarili.
    const { calls } = stubFetch(
      { status: 401, body: problemDetails(401, 'identity.unauthorized', 'Token süresi doldu.') },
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

  it('yenileme de başarısızsa oturum düşürülür', async () => {
    setToken('suresi-dolmus');
    setRefreshToken('suresi-dolmus-bilet');

    let notified = 0;
    window.addEventListener(UNAUTHORIZED_EVENT, () => {
      notified += 1;
    });

    stubFetchRoutes({
      '/auth/refresh': {
        status: 403,
        body: problemDetails(403, 'identity.refresh_token.invalid', 'Bilet geçersiz.'),
      },
      '/approvals/pending': {
        status: 401,
        body: problemDetails(401, 'identity.unauthorized', 'Token süresi doldu.'),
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
      body: problemDetails(401, 'identity.unauthorized', 'Token süresi doldu.'),
    });

    await failing(api.get('/approvals/pending'));

    expect(calls.map((c) => c.url)).toEqual(['/api/v1/approvals/pending']);
  });

  it('es zamanlı 401 alan istekler TEK bir yenileme yapar', async () => {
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

describe('429 davranışı', () => {
  it('hız sınırında oturum DÜŞÜRÜLMEZ, yalnızca istek reddedilir', async () => {
    setToken('gecerli-token');

    let notified = 0;
    window.addEventListener(UNAUTHORIZED_EVENT, () => {
      notified += 1;
    });

    stubFetch({
      status: 429,
      body: problemDetails(429, 'api.rate_limit.exceeded', 'Çok fazla istek gönderildi. 60 saniye sonra tekrar deneyin.'),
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
  it('null verildiğinde anahtar silinir', () => {
    setToken('abc');
    expect(getToken()).toBe('abc');

    setToken(null);
    expect(getToken()).toBeNull();
  });
});
