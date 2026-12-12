import { useCallback, useEffect, useRef, useState } from 'react';
import { ApiError, api } from './client';

interface QueryState<T> {
  data: T | null;
  loading: boolean;
  error: string | null;
  reload: () => void;
}

/**
 * Basit veri cekme hook'u.
 * <p>
 * KARAR NOTU: TanStack Query gibi bir kutuphane getirmedim — bu bir portfolyo projesi ve
 * onbellek/invalidation stratejisi anlatmak istedigim hikayenin parcasi degil.
 * Ihtiyac duyulan tek sey "cek, hatayi goster, elle yenile".
 * </p>
 */
export function useApiQuery<T>(path: string | null, deps: unknown[] = []): QueryState<T> {
  const [data, setData] = useState<T | null>(null);
  const [loading, setLoading] = useState(Boolean(path));
  const [error, setError] = useState<string | null>(null);
  const [nonce, setNonce] = useState(0);

  const reload = useCallback(() => setNonce((n) => n + 1), []);

  useEffect(() => {
    if (!path) {
      setData(null);
      setLoading(false);
      return;
    }

    let cancelled = false;
    setLoading(true);
    setError(null);

    api
      .get<T>(path)
      .then((result) => {
        if (!cancelled) setData(result);
      })
      .catch((err: unknown) => {
        if (cancelled) return;
        setError(err instanceof ApiError ? err.message : 'Veri alınamadı.');
      })
      .finally(() => {
        if (!cancelled) setLoading(false);
      });

    return () => {
      cancelled = true;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [path, nonce, ...deps]);

  return { data, loading, error, reload };
}

interface CursorState<TItem, TPage> {
  items: TItem[];
  page: TPage | null;
  nextCursor: string | null;
}

/**
 * Keyset (cursor) sayfalanmis bir uctan okur ve "daha yukle" ile satirlari BIRIKTIRIR.
 * <p>
 * KARAR NOTU: Sayfa numarasi tutulmaz, cunku sunucuda da yoktur. Backend'in
 * `nextCursor` degeri oldugu gibi geri gonderilir; imlecin ICI istemciyi ilgilendirmez
 * (opak bir metindir). Gelen satirlar temizlenmeden eklenir: keyset garantisi sayfalarin
 * KESISMEMESIDIR — offset olsaydi araya giren yeni kayitlar yuzunden tekrar temizligi
 * yapmak zorunda kalirdik ve bu, listenin dogru olmadiginin itirafi olurdu.
 * </p>
 * <p>
 * `selectItems` gerekli cunku zarf her ucta ayni degil: denetim izi `items`, ekstre `lines`
 * doner ve ekstre ayrica `closingBalance` gibi baslik alanlari tasir (`page` ile erisilir).
 * </p>
 */
export function useCursorQuery<TItem, TPage extends { nextCursor?: string | null }>(
  path: string | null,
  selectItems: (page: TPage) => TItem[],
  deps: unknown[] = [],
) {
  const [state, setState] = useState<CursorState<TItem, TPage>>({
    items: [],
    page: null,
    nextCursor: null,
  });
  const [loading, setLoading] = useState(Boolean(path));
  const [loadingMore, setLoadingMore] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [nonce, setNonce] = useState(0);

  // Cagiran genellikle satir ici bir lambda verir; bagimlilik listesine koymak
  // her render'da yeniden istek atmak demek olurdu.
  const select = useRef(selectItems);
  select.current = selectItems;

  const reload = useCallback(() => setNonce((n) => n + 1), []);

  useEffect(() => {
    if (!path) {
      setState({ items: [], page: null, nextCursor: null });
      setLoading(false);
      return;
    }

    let cancelled = false;
    setLoading(true);
    setError(null);

    api
      .get<TPage>(path)
      .then((result) => {
        if (cancelled) return;
        setState({
          items: select.current(result),
          page: result,
          nextCursor: result.nextCursor ?? null,
        });
      })
      .catch((err: unknown) => {
        if (cancelled) return;
        setError(err instanceof ApiError ? err.message : 'Veri alınamadı.');
      })
      .finally(() => {
        if (!cancelled) setLoading(false);
      });

    return () => {
      cancelled = true;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [path, nonce, ...deps]);

  const loadMore = useCallback(async () => {
    if (!path || !state.nextCursor || loadingMore) return;

    setLoadingMore(true);
    setError(null);

    try {
      const separator = path.includes('?') ? '&' : '?';
      const result = await api.get<TPage>(
        `${path}${separator}cursor=${encodeURIComponent(state.nextCursor)}`,
      );

      setState((current) => ({
        items: [...current.items, ...select.current(result)],
        page: result,
        nextCursor: result.nextCursor ?? null,
      }));
    } catch (err) {
      setError(err instanceof ApiError ? err.message : 'Sonraki sayfa alınamadı.');
    } finally {
      setLoadingMore(false);
    }
  }, [path, state.nextCursor, loadingMore]);

  return {
    items: state.items,
    /** En son gelen sayfanin zarfi — `closingBalance`, `unreadCount` gibi alanlar icin. */
    page: state.page,
    loading,
    loadingMore,
    error,
    hasMore: state.nextCursor !== null,
    loadMore,
    reload,
  };
}

/** Komut calistirirken hata/basari mesajini tek yerde yonetir. */
export function useCommand() {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [success, setSuccess] = useState<string | null>(null);

  const run = useCallback(async <T,>(action: () => Promise<T>, successMessage?: string): Promise<T | null> => {
    setBusy(true);
    setError(null);
    setSuccess(null);

    try {
      const result = await action();
      if (successMessage) setSuccess(successMessage);
      return result;
    } catch (err) {
      if (err instanceof ApiError) {
        // Hata kodu sabit sozlesme oldugu icin mesaja ek olarak kodu da gosteriyoruz:
        // destek ekibi log'da aramak icin buna ihtiyac duyar.
        setError(`${err.message} (${err.code})`);
      } else {
        setError('Beklenmeyen bir hata oluştu.');
      }
      return null;
    } finally {
      setBusy(false);
    }
  }, []);

  const reset = useCallback(() => {
    setError(null);
    setSuccess(null);
  }, []);

  return { busy, error, success, run, reset };
}
