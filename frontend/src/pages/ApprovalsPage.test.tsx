import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { ApprovalsPage } from './ApprovalsPage';
import type { ApprovalListItem } from '../api/types';
import { problemDetails, stubFetchRoutes } from '../test/setup';

/**
 * Onay kuyrugu ekrani.
 * <p>
 * Buradaki butonlarin gorunurlugu bir GUVENLIK kontrolu degildir — gercek kural
 * `ApprovalRequest.Approve()` icindedir ve sunucu 403 doner. Ama kullaniciya
 * basamayacagi bir butonu gostermek, gorevler ayriligini "sistem hatasi" gibi
 * hissettirir. Bu yuzden sunucunun hesapladigi `canCurrentUserDecide` /
 * `canCurrentUserWithdraw` bayraklari UI'da dogru okunmali.
 * </p>
 */
function request(overrides: Partial<ApprovalListItem> = {}): ApprovalListItem {
  return {
    approvalRequestId: 'a1b2c3d4-0000-0000-0000-000000000001',
    requestType: 'Ledger.HighValueTransfer',
    referenceId: 'ref-1',
    summary: '75.000,00 TRY transfer: TR1000000000001 -> TR1000000000002',
    amount: 75000,
    currency: 'TRY',
    makerUserId: 'maker-1',
    makerRole: 'Teller',
    requiredRole: 'BranchManager',
    matchedRuleCode: 'TRANSFER_GT_50K',
    branchId: 'branch-1',
    status: 'Pending',
    createdAtUtc: '2026-03-15T10:00:00Z',
    decidedAtUtc: null,
    checkerUserId: null,
    decisionComment: null,
    canCurrentUserDecide: false,
    blockedReason: null,
    canCurrentUserWithdraw: false,
    ...overrides,
  };
}

function renderPage(pending: ApprovalListItem[]) {
  return stubFetchRoutes({
    '/approvals/pending': { status: 200, body: pending },
    '/approvals/history': { status: 200, body: [] },
    '/approvals/rules': { status: 200, body: [] },
  });
}

describe('ApprovalsPage — karar butonlarının görünürlüğü', () => {
  it('karar veremeyen kullanıcıya Onayla/Reddet gösterilmez', async () => {
    renderPage([request({ canCurrentUserDecide: false, blockedReason: 'Kendi talebinizi onaylayamazsınız.' })]);

    render(<ApprovalsPage />);

    await screen.findByText(/75\.000,00 TRY transfer/);

    expect(screen.queryByRole('button', { name: 'Onayla' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Reddet' })).not.toBeInTheDocument();
    expect(screen.getByText('Karar veremezsiniz')).toBeInTheDocument();
  });

  it('karar verebilen kullanıcıya Onayla ve Reddet gösterilir', async () => {
    renderPage([request({ canCurrentUserDecide: true })]);

    render(<ApprovalsPage />);

    expect(await screen.findByRole('button', { name: 'Onayla' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Reddet' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Talebi geri çek' })).not.toBeInTheDocument();
  });

  it('talebi acan kişiye yalnızca "Talebi geri çek" gösterilir', async () => {
    renderPage([
      request({
        canCurrentUserDecide: false,
        canCurrentUserWithdraw: true,
        blockedReason: 'Kendi talebinizi onaylayamazsınız.',
      }),
    ]);

    render(<ApprovalsPage />);

    expect(await screen.findByRole('button', { name: 'Talebi geri çek' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Onayla' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Reddet' })).not.toBeInTheDocument();
    expect(screen.queryByText('Karar veremezsiniz')).not.toBeInTheDocument();
  });

  it('karar yetkisi geri çekme yetkisini bastırır', async () => {
    // Ikisi birden dogru olamaz (maker checker olamaz) ama sozlesme degisirse
    // ekranin cift buton gostermedigini burada gormek isteriz.
    renderPage([request({ canCurrentUserDecide: true, canCurrentUserWithdraw: true })]);

    render(<ApprovalsPage />);

    expect(await screen.findByRole('button', { name: 'Onayla' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Talebi geri çek' })).not.toBeInTheDocument();
  });

  it('kuyruk boşsa bilgilendirme satırı gösterilir', async () => {
    renderPage([]);

    render(<ApprovalsPage />);

    expect(await screen.findByText('Onay bekleyen işlem yok.')).toBeInTheDocument();
  });
});

describe('ApprovalsPage — karar akışı', () => {
  it('onay doğru uca gerekçe ile gönderilir', async () => {
    const { calls } = renderPage([request({ canCurrentUserDecide: true })]);

    render(<ApprovalsPage />);
    const user = userEvent.setup();

    await user.type(await screen.findByPlaceholderText('Gerekçe / not'), 'Müşteri teyit etti');
    await user.click(screen.getByRole('button', { name: 'Onayla' }));

    await waitFor(() =>
      expect(
        calls.some(
          (c) =>
            c.url ===
              '/api/v1/approvals/a1b2c3d4-0000-0000-0000-000000000001/approve' &&
            c.init.body === JSON.stringify({ comment: 'Müşteri teyit etti' }),
        ),
      ).toBe(true),
    );
  });

  it('gerekçesiz red isteği sunucuya hiç gitmez', async () => {
    const alert = vi.spyOn(window, 'alert').mockImplementation(() => undefined);
    const { calls } = renderPage([request({ canCurrentUserDecide: true })]);

    render(<ApprovalsPage />);
    const user = userEvent.setup();

    await user.click(await screen.findByRole('button', { name: 'Reddet' }));

    expect(alert).toHaveBeenCalledWith('Red kararında gerekçe zorunludur.');
    expect(calls.some((c) => c.url.includes('/reject'))).toBe(false);
  });

  it('gerekçesiz geri çekme isteği sunucuya hiç gitmez', async () => {
    const alert = vi.spyOn(window, 'alert').mockImplementation(() => undefined);
    const { calls } = renderPage([request({ canCurrentUserWithdraw: true })]);

    render(<ApprovalsPage />);
    const user = userEvent.setup();

    await user.click(await screen.findByRole('button', { name: 'Talebi geri çek' }));

    expect(alert).toHaveBeenCalledWith('Geri çekme gerekçesi zorunludur.');
    expect(calls.some((c) => c.url.includes('/withdraw'))).toBe(false);
  });

  it('sunucu 403 döndüğünde hata kodu kullanıcıya gösterilir', async () => {
    stubFetchRoutes({
      '/approvals/pending': { status: 200, body: [request({ canCurrentUserDecide: true })] },
      '/approvals/history': { status: 200, body: [] },
      '/approvals/rules': { status: 200, body: [] },
      '/approve': {
        status: 403,
        body: problemDetails(403, 'approval.segregation_of_duties', 'Kendi talebinizi onaylayamazsınız.'),
      },
    });

    render(<ApprovalsPage />);
    const user = userEvent.setup();

    await user.click(await screen.findByRole('button', { name: 'Onayla' }));

    expect(
      await screen.findByText(/Kendi talebinizi onaylayamazsınız\. \(approval\.segregation_of_duties\)/),
    ).toBeInTheDocument();
  });
});
