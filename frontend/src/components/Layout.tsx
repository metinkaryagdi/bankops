import { useState } from 'react';
import { NavLink, Outlet, useLocation } from 'react-router-dom';
import { useAuth } from '../auth/AuthContext';
import { useNotifications } from '../realtime/NotificationsContext';
import { Badge, formatDateTime } from './ui';
import type { Role } from '../api/types';

interface NavItem {
  to: string;
  label: string;
  roles: Role[];
}

/**
 * Menu gorunurlugu role gore filtrelenir — ama bu yalnizca KULLANICI DENEYIMIDIR.
 * Yetkilendirmenin kendisi sunucuda policy'lerle yapilir; menuyu gizlemek guvenlik degildir.
 */
const NAV_ITEMS: NavItem[] = [
  { to: '/teller', label: 'Gişe İşlemleri', roles: ['Teller', 'BranchManager', 'Admin'] },
  { to: '/accounts', label: 'Hesaplar', roles: ['Teller', 'LoanOfficer', 'BranchManager', 'ComplianceOfficer', 'BackOffice', 'Admin'] },
  { to: '/loans', label: 'Kredi Başvuruları', roles: ['LoanOfficer', 'BranchManager', 'Admin'] },
  { to: '/approvals', label: 'Onay Kuyruğu', roles: ['BranchManager', 'ComplianceOfficer', 'Admin'] },
  { to: '/compliance', label: 'Uyum / AML', roles: ['ComplianceOfficer', 'Admin'] },
  { to: '/operations', label: 'Gün Sonu', roles: ['BackOffice', 'Admin'] },
  { to: '/outbox', label: 'Olay Kuyruğu', roles: ['BackOffice', 'Admin'] },
  { to: '/audit', label: 'Denetim İzi', roles: ['Teller', 'LoanOfficer', 'BranchManager', 'ComplianceOfficer', 'BackOffice', 'Admin'] },
  { to: '/admin', label: 'Yönetim', roles: ['Admin'] },
  // Sifre degistirme her role acik: kendi kimligini yonetmek bir yetki degil, bir haktir.
  { to: '/profile', label: 'Hesabım', roles: ['Teller', 'LoanOfficer', 'BranchManager', 'ComplianceOfficer', 'BackOffice', 'Admin'] },
];

export function Layout() {
  const { user, logout } = useAuth();
  const location = useLocation();

  if (!user) return null;

  const visibleItems = NAV_ITEMS.filter((item) => item.roles.includes(user.role));
  const currentTitle = visibleItems.find((item) => location.pathname.startsWith(item.to))?.label ?? 'BankOps';

  return (
    <div className="shell">
      <aside className="sidebar">
        <div className="brand">
          <span className="brand__name">BankOps</span>
          <span className="brand__tag">iç sistem</span>
        </div>

        <nav className="nav">
          {visibleItems.map((item) => (
            <NavLink
              key={item.to}
              to={item.to}
              className={({ isActive }) => `nav__link${isActive ? ' is-active' : ''}`}
            >
              {item.label}
            </NavLink>
          ))}
        </nav>

        <div className="sidebar__footer">
          <div className="who">
            <div className="who__name">{user.fullName}</div>
            <div className="who__meta">
              {user.role}
              {user.branchCode ? ` · ${user.branchCode}` : ''}
            </div>
          </div>
          <button type="button" className="ghost small" onClick={logout}>
            Çıkış yap
          </button>
        </div>
      </aside>

      <div className="main">
        <header className="topbar">
          <span className="topbar__title">{currentTitle}</span>
          <div className="topbar__right">
            <NotificationBell />
          </div>
        </header>

        <div className="content">
          <Outlet />
        </div>
      </div>
    </div>
  );
}

/**
 * Bildirim rozeti.
 * <p>
 * Rozet artik "bu oturumda kac yayin geldi"yi degil, SUNUCUDAKI okunmamis sayisini
 * gosterir: baglantisi kopmusken gelen bildirimler de sayilir. Panelin acilmasi
 * bildirimleri okundu SAYMAZ — okundu bilgisi kalici bir karardir ve kullanicinin
 * acik hareketiyle verilir.
 * </p>
 */
function NotificationBell() {
  const { notifications, connected, unreadCount, loading, loadingMore, hasMore, markRead, markAllRead, loadMore } =
    useNotifications();
  const [open, setOpen] = useState(false);

  return (
    <div className="notifications">
      <div className="row">
        <span
          className={`dot ${connected ? 'dot--on' : 'dot--off'}`}
          title={connected ? 'Gerçek zamanlı bağlantı aktif' : 'Bağlantı yok'}
        />
        <button type="button" className="ghost small" onClick={() => setOpen((current) => !current)}>
          Bildirimler {unreadCount > 0 && <Badge tone="danger">{unreadCount}</Badge>}
        </button>
      </div>

      {open && (
        <div className="notifications__panel">
          {unreadCount > 0 && (
            <div className="notifications__actions">
              <button type="button" className="ghost small" onClick={() => void markAllRead()}>
                Tümünü okundu işaretle
              </button>
            </div>
          )}

          {notifications.length === 0 ? (
            <div className="notification">
              <div className="notification__body">
                {loading
                  ? 'Bildirimler yükleniyor...'
                  : 'Henüz bildirim yok. Onay taleplerinde, şüpheli işlemlerde ve gün sonu ' +
                    'tamamlandığında buraya bildirim düşer.'}
              </div>
            </div>
          ) : (
            notifications.map((notification) => (
              <div
                key={notification.notificationId}
                className={
                  `notification notification--${notification.severity}` +
                  (notification.readAtUtc ? ' notification--read' : '')
                }
                title={notification.readAtUtc ? 'Okundu' : 'Okundu işaretlemek için tıklayın'}
                onClick={() => {
                  if (!notification.readAtUtc) void markRead(notification.notificationId);
                }}
              >
                <div className="notification__title">{notification.title}</div>
                <div className="notification__body">{notification.body}</div>
                <div className="notification__time">{formatDateTime(notification.createdAtUtc)}</div>
              </div>
            ))
          )}

          {hasMore && (
            <div className="notifications__actions">
              <button
                type="button"
                className="ghost small"
                disabled={loadingMore}
                onClick={() => void loadMore()}
              >
                {loadingMore ? 'Yükleniyor...' : 'Daha eskisini yükle'}
              </button>
            </div>
          )}
        </div>
      )}
    </div>
  );
}
