import * as signalR from '@microsoft/signalr';
import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState } from 'react';
import type { ReactNode } from 'react';
import { useAuth } from '../auth/AuthContext';
import { api } from '../api/client';
import type { NotificationInboxItem, NotificationInboxResponse } from '../api/types';

interface NotificationsState {
  notifications: NotificationInboxItem[];
  connected: boolean;
  unreadCount: number;
  loading: boolean;
  loadingMore: boolean;
  hasMore: boolean;
  markRead: (notificationId: string) => Promise<void>;
  markAllRead: () => Promise<void>;
  loadMore: () => Promise<void>;
  reload: () => void;
}

const NotificationsContext = createContext<NotificationsState | null>(null);

/**
 * Ilk sayfa bilincli olarak kucuk: rozet gercek okunmamis sayisini SUNUCUDAN alir
 * (`unreadCount`), yani dogru rozet icin kutunun tamamini indirmeye gerek yoktur.
 * Daha eskisi imlecle istenir.
 */
const TAKE = 20;

/** Bir yayin dalgasinda tek istek atmak icin kucuk bir bekleme. */
const RELOAD_DEBOUNCE_MS = 250;

/**
 * Bildirim gelen kutusu.
 * <p>
 * KARAR NOTU: SignalR mesaji artik EKRANA BASILAN VERI degil, "gelen kutun degisti"
 * SINYALIDIR; dogruluk kaynagi sunucudaki kutudur. Gerekcesi iki tane:
 * (a) okundu isaretleyebilmek icin satirin kimligi gerekir, yayin mesajinda o yoktur;
 * (b) baglantisi kopmus kullanicinin kacirdigi bildirimler yalnizca kutudan gelebilir —
 * yayina guvenen bir istemci onlari asla goremezdi.
 * Kayit yayindan ONCE yazildigi icin sinyal geldiginde satir kesinlikle vardir.
 * </p>
 */
export function NotificationsProvider({ children }: { children: ReactNode }) {
  const { token, user } = useAuth();
  const [notifications, setNotifications] = useState<NotificationInboxItem[]>([]);
  const [unreadCount, setUnreadCount] = useState(0);
  const [connected, setConnected] = useState(false);
  const [loading, setLoading] = useState(false);
  const [loadingMore, setLoadingMore] = useState(false);
  const [nextCursor, setNextCursor] = useState<string | null>(null);
  const [nonce, setNonce] = useState(0);

  const reload = useCallback(() => setNonce((n) => n + 1), []);

  // Yayin dalgasini tek istege indirger (gun sonu gibi coklu bildirim ureten akislar).
  const debounceRef = useRef<ReturnType<typeof setTimeout> | null>(null);
  const scheduleReload = useCallback(() => {
    if (debounceRef.current) clearTimeout(debounceRef.current);
    debounceRef.current = setTimeout(reload, RELOAD_DEBOUNCE_MS);
  }, [reload]);

  useEffect(() => {
    if (!user) {
      setNotifications([]);
      setUnreadCount(0);
      setNextCursor(null);
      return;
    }

    let cancelled = false;
    setLoading(true);

    api
      .get<NotificationInboxResponse>(`/notifications?take=${TAKE}`)
      .then((response) => {
        if (cancelled) return;
        // Tazeleme daima ILK sayfaya doner: yeni bir bildirim geldiginde "daha yukle" ile
        // acilmis eski sayfalari korumak, listenin basina yeni satir eklerken imlec
        // zincirini kirardi. Kullanici gerekirse tekrar asagi iner.
        setNotifications(response.items);
        setUnreadCount(response.unreadCount);
        setNextCursor(response.nextCursor);
      })
      .catch(() => {
        // Bildirim kutusunun okunamamasi operasyonu durdurmaz; rozet sessizce sifir kalir.
        if (!cancelled) setUnreadCount(0);
      })
      .finally(() => {
        if (!cancelled) setLoading(false);
      });

    return () => {
      cancelled = true;
    };
  }, [user, nonce]);

  // Baglanti nesneye degil KIMLIGE baglidir: giriste profil iki kez yuklenir (login akisi
  // ve token degisimini izleyen effect) ve her seferinde yeni bir `user` nesnesi gelir.
  // Nesneye baglansaydi ilk baglanti "negotiate" sirasinda kapatilip yeniden acilir,
  // konsola her giriste bir hata duserdi.
  const userId = user?.userId ?? null;

  useEffect(() => {
    if (!token || !userId) {
      setConnected(false);
      return;
    }

    // WebSocket el sikismasinda Authorization header tasinamadigi icin
    // token'i accessTokenFactory ile veriyoruz; backend bunu /hubs altinda query'den okur.
    const connection = new signalR.HubConnectionBuilder()
      .withUrl('/hubs/operations', { accessTokenFactory: () => token })
      .withAutomaticReconnect([0, 2000, 5000, 10000, 30000])
      .configureLogging(signalR.LogLevel.Warning)
      .build();

    connection.on('notification', () => scheduleReload());

    // Yeniden baglanma sirasinda kacirilan bildirimler olabilir; kutuyu tazele.
    connection.onreconnected(() => {
      setConnected(true);
      scheduleReload();
    });
    connection.onreconnecting(() => setConnected(false));
    connection.onclose(() => setConnected(false));

    // StrictMode geliştirmede effect'i iki kez calistirir: ilk baglanti daha
    // "negotiate" asamasindayken iptal edilir. Bu BEKLENEN bir iptaldir, hata degil —
    // bu yuzden yalnizca hala gecerli olan baglantinin sonucunu dikkate aliyoruz.
    let disposed = false;

    connection
      .start()
      .then(() => {
        if (disposed) void connection.stop();
        else setConnected(true);
      })
      .catch(() => {
        if (!disposed) setConnected(false);
      });

    return () => {
      disposed = true;
      void connection.stop();
    };
  }, [token, userId, scheduleReload]);

  useEffect(
    () => () => {
      if (debounceRef.current) clearTimeout(debounceRef.current);
    },
    [],
  );

  const markRead = useCallback(async (notificationId: string) => {
    const now = new Date().toISOString();

    // Iyimser guncelleme: rozet tiklamayla ayni anda dusmeli. Istek patlarsa
    // bir sonraki tazelemede sunucunun durumu geri gelir.
    setNotifications((current) =>
      current.map((item) => (item.notificationId === notificationId && !item.readAtUtc
        ? { ...item, readAtUtc: now }
        : item)),
    );
    setUnreadCount((current) => Math.max(0, current - 1));

    await api.post<void>(`/notifications/${notificationId}/read`).catch(() => undefined);
  }, []);

  const loadMore = useCallback(async () => {
    if (!nextCursor) return;

    setLoadingMore(true);

    try {
      const response = await api.get<NotificationInboxResponse>(
        `/notifications?take=${TAKE}&cursor=${encodeURIComponent(nextCursor)}`,
      );

      // Keyset garantisi sayfalarin kesismemesidir; tekrar temizligi gerekmez.
      setNotifications((current) => [...current, ...response.items]);
      setUnreadCount(response.unreadCount);
      setNextCursor(response.nextCursor);
    } catch {
      // Eski bildirimlerin yuklenememesi operasyonu durdurmaz; rozet ve mevcut liste durur.
    } finally {
      setLoadingMore(false);
    }
  }, [nextCursor]);

  const markAllRead = useCallback(async () => {
    const now = new Date().toISOString();

    setNotifications((current) =>
      current.map((item) => (item.readAtUtc ? item : { ...item, readAtUtc: now })),
    );
    setUnreadCount(0);

    await api.post<number>('/notifications/read-all').catch(() => undefined);
  }, []);

  const value = useMemo<NotificationsState>(
    () => ({
      notifications,
      connected,
      unreadCount,
      loading,
      loadingMore,
      hasMore: nextCursor !== null,
      markRead,
      markAllRead,
      loadMore,
      reload,
    }),
    [
      notifications, connected, unreadCount, loading, loadingMore, nextCursor,
      markRead, markAllRead, loadMore, reload,
    ],
  );

  return <NotificationsContext value={value}>{children}</NotificationsContext>;
}

export function useNotifications(): NotificationsState {
  const context = useContext(NotificationsContext);
  if (!context) throw new Error('useNotifications yalnızca NotificationsProvider içinde kullanılabilir.');
  return context;
}
