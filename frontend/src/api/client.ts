import type { ApiProblem } from './types';

const API_PREFIX = '/api/v1';

/** Token'i tutan tek yer. Sayfa yenilendiginde localStorage'dan geri yuklenir. */
const TOKEN_KEY = 'bankops.token';

const REFRESH_TOKEN_KEY = 'bankops.refreshToken';

export function getToken(): string | null {
  return localStorage.getItem(TOKEN_KEY);
}

export function setToken(token: string | null): void {
  if (token) localStorage.setItem(TOKEN_KEY, token);
  else localStorage.removeItem(TOKEN_KEY);
}

export function getRefreshToken(): string | null {
  return localStorage.getItem(REFRESH_TOKEN_KEY);
}

export function setRefreshToken(token: string | null): void {
  if (token) localStorage.setItem(REFRESH_TOKEN_KEY, token);
  else localStorage.removeItem(REFRESH_TOKEN_KEY);
}

export function clearSession(): void {
  setToken(null);
  setRefreshToken(null);
}

/**
 * Oturumun sunucu tarafinda dustugu her yerde yayinlanir.
 * <p>
 * KARAR NOTU: 401 karsiliginda token'i temizlemek ISTEMCININ isidir ve tek dogru yeri
 * burasidir — her istek buradan gecer. Onceden temizleme yalnizca acilistaki `/auth/me`
 * ile giris akisinda yapiliyordu; oturum SIRASINDA suresi dolan bir token localStorage'da
 * kalir ve kullanici her ekranda 401 alan bozuk bir sayfada asili kalirdi.
 * Olay, React durumunu da tazelemek icin gerekli: localStorage'i temizlemek AuthContext'e
 * kendiliginden haber vermez.
 * </p>
 * <p>
 * Access token 15 dakikaya inince bu olay COK SIK tetiklenirdi; araya sessiz yenileme
 * girdi. Sozlesme degismedi: olay yalnizca <b>yenileme de basarisiz oldugunda</b>
 * yayinlanir — yani hala "oturum gercekten dustu" demektir.
 * </p>
 */
export const UNAUTHORIZED_EVENT = 'bankops:unauthorized';

/**
 * Backend'in ProblemDetails yanitini tasiyan hata tipi.
 * `errorCode` alani sabit bir sozlesmedir (ornegin `ledger.insufficient_funds`),
 * bu yuzden UI mesaji metin eslestirmeye degil KODA gore secebilir.
 */
export class ApiError extends Error {
  constructor(
    readonly status: number,
    readonly problem: ApiProblem,
  ) {
    super(problem.detail || problem.title || `HTTP ${status}`);
    this.name = 'ApiError';
  }

  get code(): string {
    return this.problem.errorCode ?? this.problem.title ?? 'unknown';
  }

  /** Oturum dustu mu? (401 veya token suresi bitti) */
  get isUnauthorized(): boolean {
    return this.status === 401;
  }

  /**
   * Istek hizi sinirina takildi mi?
   * <p>
   * 429, 401'den ayri ele alinmalidir: oturum GECERLIDIR, yalnizca bu istek reddedildi.
   * Token'i temizlemek kullaniciyi bir hiz siniri yuzunden giris ekranina atardi.
   * </p>
   */
  get isRateLimited(): boolean {
    return this.status === 429;
  }
}

const REFRESH_PATH = '/auth/refresh';

/**
 * Ayni anda giden birden fazla istek 401 alirsa TEK bir yenileme yapilir.
 * <p>
 * KARAR NOTU: Bir ekran acilirken 3-4 uc paralel cagrilir. Her biri kendi yenilemesini
 * baslatsaydi rotasyon yuzunden yarisi kaybeder ve — daha kotusu — sunucu bunu
 * <b>yeniden kullanim saldirisi</b> sayip kullanicinin tum biletlerini dusururdu.
 * Yani es zamanlilik burada bir performans detayi degil, DOGRULUK meselesidir.
 * </p>
 */
let refreshInFlight: Promise<boolean> | null = null;

async function refreshSession(): Promise<boolean> {
  const refreshToken = getRefreshToken();
  if (!refreshToken) return false;

  const response = await fetch(`${API_PREFIX}${REFRESH_PATH}`, {
    method: 'POST',
    headers: { Accept: 'application/json', 'Content-Type': 'application/json' },
    body: JSON.stringify({ refreshToken }),
  });

  if (!response.ok) return false;

  const text = await response.text();
  const payload = text ? JSON.parse(text) : null;

  if (!payload?.accessToken || !payload?.refreshToken) return false;

  setToken(payload.accessToken);
  setRefreshToken(payload.refreshToken);
  return true;
}

function refreshOnce(): Promise<boolean> {
  refreshInFlight ??= refreshSession()
    .catch(() => false)
    .finally(() => {
      refreshInFlight = null;
    });

  return refreshInFlight;
}

async function send(path: string, init: RequestInit): Promise<Response> {
  const token = getToken();

  const headers = new Headers(init.headers);
  headers.set('Accept', 'application/json');
  if (init.body) headers.set('Content-Type', 'application/json');
  if (token) headers.set('Authorization', `Bearer ${token}`);

  return fetch(`${API_PREFIX}${path}`, { ...init, headers });
}

async function request<T>(path: string, init: RequestInit = {}): Promise<T> {
  let response = await send(path, init);

  // SESSIZ YENILEME: access token 15 dakika yasar; kullanicinin bunu hissetmemesi gerekir.
  // Yenileme ucunun kendisi bu yoldan GECMEZ (sonsuz dongu olurdu).
  if (response.status === 401 && path !== REFRESH_PATH && getRefreshToken()) {
    if (await refreshOnce()) {
      response = await send(path, init);
    }
  }

  if (response.status === 204) return undefined as T;

  const text = await response.text();
  const payload = text ? JSON.parse(text) : null;

  if (!response.ok) {
    // Buraya gelen bir 401, yenilemenin de basarisiz oldugu (ya da hic bilet olmadigi)
    // anlamina gelir: oturum gercekten dusmustur.
    if (response.status === 401 && getToken()) {
      clearSession();
      window.dispatchEvent(new Event(UNAUTHORIZED_EVENT));
    }

    throw new ApiError(response.status, {
      status: response.status,
      title: payload?.title ?? 'error',
      detail: payload?.detail ?? response.statusText,
      errorCode: payload?.errorCode,
      errorType: payload?.errorType,
      correlationId: payload?.correlationId,
    });
  }

  return payload as T;
}

export const api = {
  get: <T>(path: string) => request<T>(path),
  post: <T>(path: string, body?: unknown) =>
    request<T>(path, { method: 'POST', body: body === undefined ? undefined : JSON.stringify(body) }),
  put: <T>(path: string, body?: unknown) =>
    request<T>(path, { method: 'PUT', body: body === undefined ? undefined : JSON.stringify(body) }),
};

/**
 * Idempotency anahtari uretir.
 * <p>
 * KRITIK: Bu anahtar kullanicinin BASLATTIGI islem basina bir kez uretilir ve
 * yeniden denemelerde AYNI kalir. Her retry'da yeni anahtar uretmek idempotency'yi
 * anlamsiz kilardi — asil koruma tam da tekrar gonderime karsidir.
 * </p>
 */
export function newRequestId(prefix: string): string {
  return `${prefix}-${crypto.randomUUID()}`;
}
