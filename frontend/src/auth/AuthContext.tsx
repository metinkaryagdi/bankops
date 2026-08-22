import { createContext, useCallback, useContext, useEffect, useMemo, useState } from 'react';
import type { ReactNode } from 'react';
import {
  api,
  ApiError,
  clearSession,
  getRefreshToken,
  getToken,
  setRefreshToken,
  setToken,
  UNAUTHORIZED_EVENT,
} from '../api/client';
import type { CurrentUserProfile, LoginResponse, Role } from '../api/types';

interface AuthState {
  user: CurrentUserProfile | null;
  token: string | null;
  loading: boolean;
  error: string | null;
  login: (userName: string, password: string) => Promise<void>;
  logout: () => void;
  /** Sifre degisiminden sonra oturumu birakir (sunucu tum biletleri dusurdu). */
  endSessionAfterPasswordChange: () => void;
  can: (capability: string) => boolean;
  isInRole: (...roles: Role[]) => boolean;
}

const AuthContext = createContext<AuthState | null>(null);

export function AuthProvider({ children }: { children: ReactNode }) {
  const [user, setUser] = useState<CurrentUserProfile | null>(null);
  const [token, setTokenState] = useState<string | null>(getToken());
  const [loading, setLoading] = useState(Boolean(getToken()));
  const [error, setError] = useState<string | null>(null);

  // Sayfa yenilendiginde token'dan oturumu geri yukle.
  useEffect(() => {
    if (!token) {
      setLoading(false);
      return;
    }

    let cancelled = false;

    api
      .get<CurrentUserProfile>('/auth/me')
      .then((profile) => {
        if (!cancelled) setUser(profile);
      })
      .catch(() => {
        // Buraya ancak sessiz yenileme de basarisiz olunca gelinir: oturum gercekten dustu.
        if (!cancelled) {
          clearSession();
          setTokenState(null);
          setUser(null);
        }
      })
      .finally(() => {
        if (!cancelled) setLoading(false);
      });

    return () => {
      cancelled = true;
    };
  }, [token]);

  // Oturum SIRASINDA suresi dolan token'i istemci katmani temizler; burada yalnizca
  // React durumunu tazeliyoruz ki kullanici bozuk bir ekranda degil giris ekraninda dursun.
  useEffect(() => {
    function onUnauthorized() {
      setTokenState(null);
      setUser(null);
    }

    window.addEventListener(UNAUTHORIZED_EVENT, onUnauthorized);
    return () => window.removeEventListener(UNAUTHORIZED_EVENT, onUnauthorized);
  }, []);

  const login = useCallback(async (userName: string, password: string) => {
    setError(null);
    setLoading(true);

    try {
      const response = await api.post<LoginResponse>('/auth/login', { userName, password });
      setToken(response.accessToken);
      setRefreshToken(response.refreshToken);
      setTokenState(response.accessToken);

      const profile = await api.get<CurrentUserProfile>('/auth/me');
      setUser(profile);
    } catch (err) {
      const message =
        err instanceof ApiError ? err.message : 'Giris yapilamadi. Sunucuya ulasilamiyor olabilir.';
      setError(message);
      clearSession();
      setTokenState(null);
      throw err;
    } finally {
      setLoading(false);
    }
  }, []);

  const logout = useCallback(() => {
    const refreshToken = getRefreshToken();

    // Yerel durum ONCE temizlenir: sunucuya ulasilamasa bile kullanici cikmis olmalidir.
    // Bilet iptali "en iyi caba"dir; basarisiz olursa bilet zaten omru dolunca duser.
    clearSession();
    setTokenState(null);
    setUser(null);
    setError(null);

    if (refreshToken) {
      void api.post<void>('/auth/logout', { refreshToken }).catch(() => undefined);
    }
  }, []);

  /**
   * Sifre degisimi TUM biletleri dusurur — kendi biletimiz dahil. Bu yuzden istemcinin
   * de oturumu birakmasi gerekir; aksi halde elinde calismayan bir biletle kalir ve
   * ilk 401'de zaten giris ekranina duserdi. Acikca yapmak daha durust.
   */
  const endSessionAfterPasswordChange = useCallback(() => {
    clearSession();
    setTokenState(null);
    setUser(null);
  }, []);

  const value = useMemo<AuthState>(
    () => ({
      user,
      token,
      loading,
      error,
      login,
      logout,
      endSessionAfterPasswordChange,
      // UI ipucu: gercek yetkilendirme SUNUCUDA policy'lerle yapilir.
      can: (capability: string) => user?.capabilities.includes(capability) ?? false,
      isInRole: (...roles: Role[]) => (user ? roles.includes(user.role) : false),
    }),
    [user, token, loading, error, login, logout, endSessionAfterPasswordChange],
  );

  return <AuthContext value={value}>{children}</AuthContext>;
}

export function useAuth(): AuthState {
  const context = useContext(AuthContext);
  if (!context) throw new Error('useAuth yalnizca AuthProvider icinde kullanilabilir.');
  return context;
}
