import { act, renderHook, waitFor } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { api } from './client';
import { useApiQuery, useCommand, useCursorQuery } from './useApi';
import { problemDetails, stubFetch } from '../test/setup';

describe('useApiQuery', () => {
  it('yükleniyor -> veri gelince hazır durumuna geçer', async () => {
    stubFetch({ status: 200, body: [{ accountId: '1' }] });

    const { result } = renderHook(() => useApiQuery<{ accountId: string }[]>('/ledger/accounts'));

    expect(result.current.loading).toBe(true);

    await waitFor(() => expect(result.current.loading).toBe(false));
    expect(result.current.data).toEqual([{ accountId: '1' }]);
    expect(result.current.error).toBeNull();
  });

  it('hata durumunda veri null kalır ve mesaj gösterilir', async () => {
    stubFetch({ status: 403, body: problemDetails(403, 'audit.forbidden', 'Bu kapsamı göremezsiniz.') });

    const { result } = renderHook(() => useApiQuery('/audit/log'));

    await waitFor(() => expect(result.current.loading).toBe(false));
    expect(result.current.data).toBeNull();
    expect(result.current.error).toBe('Bu kapsamı göremezsiniz.');
  });

  it('yol null ise istek hiç yapılmaz', async () => {
    const { fetchMock } = stubFetch({ status: 200, body: {} });

    const { result } = renderHook(() => useApiQuery(null));

    await waitFor(() => expect(result.current.loading).toBe(false));
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it('reload aynı yolu yeniden çeker', async () => {
    const { fetchMock } = stubFetch({ status: 200, body: [] });

    const { result } = renderHook(() => useApiQuery('/approvals/pending'));
    await waitFor(() => expect(result.current.loading).toBe(false));

    act(() => result.current.reload());
    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(2));
  });

  it('önceki hata başarılı yenilemede temizlenir', async () => {
    stubFetch(
      { status: 500, body: problemDetails(500, 'unexpected', 'patladı') },
      { status: 200, body: [] },
    );

    const { result } = renderHook(() => useApiQuery('/approvals/pending'));
    await waitFor(() => expect(result.current.error).toBe('patladı'));

    // `error` yenilemenin ILK aninda sifirlanir; veri gelene kadar beklemek gerekiyor,
    // aksi halde test yariyolda dogru sonucu okuyup gecerdi.
    act(() => result.current.reload());
    await waitFor(() => expect(result.current.data).toEqual([]));
    expect(result.current.error).toBeNull();
  });
});

/**
 * Keyset sayfalama.
 * <p>
 * Dogrulanan sozlesme: imlec ISTEMCININ URETTIGI bir sey degildir — sunucudan gelen
 * `nextCursor` oldugu gibi geri gonderilir. Bu yuzden testler imlecin icine bakmaz,
 * yalnizca "geri gonderildi mi" ve "satirlar birikti mi" sorularini sorar.
 * </p>
 */
describe('useCursorQuery', () => {
  interface Row {
    id: number;
  }

  const page = (ids: number[], nextCursor: string | null) => ({
    items: ids.map((id) => ({ id })),
    nextCursor,
    hasMore: nextCursor !== null,
  });

  it('ilk sayfayı çeker ve devamı varsa hasMore bildirir', async () => {
    stubFetch({ status: 200, body: page([3, 2], 'imlec-1') });

    const { result } = renderHook(() =>
      useCursorQuery<Row, { items: Row[]; nextCursor: string | null }>('/audit/log?take=2', (p) => p.items),
    );

    await waitFor(() => expect(result.current.loading).toBe(false));

    expect(result.current.items).toEqual([{ id: 3 }, { id: 2 }]);
    expect(result.current.hasMore).toBe(true);
  });

  it('loadMore sunucudan gelen imleci geri gönderir ve satırları BİRİKTİRİR', async () => {
    const { calls } = stubFetch(
      { status: 200, body: page([3, 2], 'imlec-1') },
      { status: 200, body: page([1], null) },
    );

    const { result } = renderHook(() =>
      useCursorQuery<Row, { items: Row[]; nextCursor: string | null }>('/audit/log?take=2', (p) => p.items),
    );

    await waitFor(() => expect(result.current.hasMore).toBe(true));

    await act(async () => {
      await result.current.loadMore();
    });

    // Ikinci istek imleci tasimali; sayfa NUMARASI diye bir sey yoktur.
    expect(calls[1].url).toBe('/api/v1/audit/log?take=2&cursor=imlec-1');

    // Onceki sayfa DUSMEZ: keyset garantisi sayfalarin kesismemesidir.
    await waitFor(() => expect(result.current.items).toEqual([{ id: 3 }, { id: 2 }, { id: 1 }]));
    expect(result.current.hasMore).toBe(false);
  });

  it('devamı yokken loadMore istek atmaz', async () => {
    const { fetchMock } = stubFetch({ status: 200, body: page([1], null) });

    const { result } = renderHook(() =>
      useCursorQuery<Row, { items: Row[]; nextCursor: string | null }>('/audit/log', (p) => p.items),
    );

    await waitFor(() => expect(result.current.loading).toBe(false));
    expect(result.current.hasMore).toBe(false);

    await act(async () => {
      await result.current.loadMore();
    });

    expect(fetchMock).toHaveBeenCalledTimes(1);
  });

  it('sonraki sayfa patlarsa eldeki satırlar KAYBOLMAZ', async () => {
    stubFetch(
      { status: 200, body: page([3, 2], 'imlec-1') },
      { status: 400, body: problemDetails(400, 'api.cursor.invalid', 'Sayfalama imleci geçersiz.') },
    );

    const { result } = renderHook(() =>
      useCursorQuery<Row, { items: Row[]; nextCursor: string | null }>('/audit/log', (p) => p.items),
    );

    await waitFor(() => expect(result.current.hasMore).toBe(true));

    await act(async () => {
      await result.current.loadMore();
    });

    await waitFor(() => expect(result.current.error).toBe('Sayfalama imleci geçersiz.'));
    expect(result.current.items).toEqual([{ id: 3 }, { id: 2 }]);
  });
});

describe('useCommand', () => {
  it('başarılı komut başarı mesajı bırakır', async () => {
    stubFetch({ status: 200, body: { ok: true } });

    const { result } = renderHook(() => useCommand());

    await act(async () => {
      await result.current.run(() => api.post('/approvals/1/approve', { comment: 'olur' }), 'İşlem onaylandı.');
    });

    expect(result.current.success).toBe('İşlem onaylandı.');
    expect(result.current.error).toBeNull();
    expect(result.current.busy).toBe(false);
  });

  it('iş kuralı hatasında mesajla birlikte errorCode gösterilir', async () => {
    stubFetch({
      status: 403,
      body: problemDetails(403, 'approval.segregation_of_duties', 'Kendi talebinizi onaylayamazsınız.'),
    });

    const { result } = renderHook(() => useCommand());

    let returned: unknown = 'başlangıç';
    await act(async () => {
      returned = await result.current.run(() => api.post('/approvals/1/approve', { comment: 'olur' }), 'Olur.');
    });

    // Destek ekibi log'da arayabilsin diye kod mesaja EKLENIR, mesajin yerine gecmez.
    expect(result.current.error).toBe('Kendi talebinizi onaylayamazsınız. (approval.segregation_of_duties)');
    expect(result.current.success).toBeNull();
    expect(returned).toBeNull();
  });

  it('ağ hatası genel mesaja düşer', async () => {
    const { result } = renderHook(() => useCommand());

    await act(async () => {
      await result.current.run(() => Promise.reject(new TypeError('failed to fetch')), 'Olur.');
    });

    expect(result.current.error).toBe('Beklenmeyen bir hata oluştu.');
  });

  it('yeni komut önceki hatayı temizler', async () => {
    stubFetch(
      { status: 422, body: problemDetails(422, 'ledger.insufficient_funds', 'Bakiye yetersiz.') },
      { status: 200, body: {} },
    );

    const { result } = renderHook(() => useCommand());

    await act(async () => {
      await result.current.run(() => api.post('/ledger/transactions/withdraw', {}), 'Çekildi.');
    });
    expect(result.current.error).toContain('ledger.insufficient_funds');

    await act(async () => {
      await result.current.run(() => api.post('/ledger/transactions/withdraw', {}), 'Çekildi.');
    });
    expect(result.current.error).toBeNull();
    expect(result.current.success).toBe('Çekildi.');
  });

  it('reset her iki mesajı da siler', async () => {
    stubFetch({ status: 200, body: {} });

    const { result } = renderHook(() => useCommand());

    await act(async () => {
      await result.current.run(() => api.post('/approvals/1/approve', {}), 'Onaylandı.');
    });
    expect(result.current.success).toBe('Onaylandı.');

    act(() => result.current.reset());
    expect(result.current.success).toBeNull();
    expect(result.current.error).toBeNull();
  });
});
