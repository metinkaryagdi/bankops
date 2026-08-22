import '@testing-library/jest-dom/vitest';
import { cleanup } from '@testing-library/react';
import { afterEach, vi } from 'vitest';

// Node 22'nin yerlesik (deneysel) `localStorage`i jsdom'unkini golgeliyor ve dosya yolu
// verilmedigi icin her cagrida patliyor. Token deposu testlerin merkezinde oldugu icin
// bellek ici basit bir uygulama kuruluyor.
class MemoryStorage implements Storage {
  private entries = new Map<string, string>();

  get length(): number {
    return this.entries.size;
  }

  clear(): void {
    this.entries.clear();
  }

  getItem(key: string): string | null {
    return this.entries.get(key) ?? null;
  }

  key(index: number): string | null {
    return [...this.entries.keys()][index] ?? null;
  }

  removeItem(key: string): void {
    this.entries.delete(key);
  }

  setItem(key: string, value: string): void {
    this.entries.set(key, String(value));
  }
}

Object.defineProperty(globalThis, 'localStorage', {
  value: new MemoryStorage(),
  configurable: true,
  writable: true,
});

// Her testten sonra DOM ve taklit edilen `fetch` sifirlanir; testler birbirinin
// localStorage'ini veya cagri gecmisini gormemelidir.
afterEach(() => {
  cleanup();
  localStorage.clear();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

/**
 * ProblemDetails uretir. Backend hata sozlesmesi sabittir: `errorCode` her zaman
 * `modul.konu.durum` desenindedir ve UI mesaj metnine degil BU KODA gore davranir.
 */
export function problemDetails(status: number, errorCode: string, detail: string) {
  return {
    status,
    title: errorCode,
    detail,
    errorCode,
    errorType: 'BusinessRule',
    correlationId: '0HN9TEST',
  };
}

interface StubResponse {
  status: number;
  body?: unknown;
}

/** `fetch`i sirali yanitlarla taklit eder ve yapilan cagrilari kaydeder. */
export function stubFetch(...responses: StubResponse[]) {
  const calls: { url: string; init: RequestInit }[] = [];
  let index = 0;

  const fetchMock = vi.fn(async (input: RequestInfo | URL, init: RequestInit = {}) => {
    calls.push({ url: String(input), init });

    const stub = responses[Math.min(index, responses.length - 1)];
    index += 1;

    const text = stub.body === undefined ? '' : JSON.stringify(stub.body);

    return {
      ok: stub.status >= 200 && stub.status < 300,
      status: stub.status,
      statusText: `HTTP ${stub.status}`,
      text: async () => text,
    } as Response;
  });

  vi.stubGlobal('fetch', fetchMock);
  return { calls, fetchMock };
}

/**
 * `fetch`i YOLA gore taklit eder. Bir ekran acilirken birden fazla uc paralel cagrildiginda
 * (onay kuyrugu + gecmis + kurallar) sirali taklit kirilgan olurdu.
 */
export function stubFetchRoutes(routes: Record<string, StubResponse>) {
  const calls: { url: string; init: RequestInit }[] = [];

  const fetchMock = vi.fn(async (input: RequestInfo | URL, init: RequestInit = {}) => {
    const url = String(input);
    calls.push({ url, init });

    const match = Object.keys(routes).find((path) => url.includes(path));
    const stub = match ? routes[match] : { status: 404, body: { status: 404, title: 'not_found' } };
    const text = stub.body === undefined ? '' : JSON.stringify(stub.body);

    return {
      ok: stub.status >= 200 && stub.status < 300,
      status: stub.status,
      statusText: `HTTP ${stub.status}`,
      text: async () => text,
    } as Response;
  });

  vi.stubGlobal('fetch', fetchMock);
  return { calls, fetchMock };
}
