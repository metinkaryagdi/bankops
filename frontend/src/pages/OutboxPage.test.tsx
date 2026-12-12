import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { OutboxPage } from './OutboxPage';
import type { OutboxDeadLetterItem, OutboxDeadLetterPage } from '../api/types';
import { problemDetails, stubFetchRoutes } from '../test/setup';

/**
 * Outbox dead-letter ekrani.
 * <p>
 * Dogrulanan sey React ayrintisi degil, ekranin OPERASYONEL DURUSU: teslim edilemeyen bir
 * olay gorunur mu, neden dustugu okunabiliyor mu, "yeniden teslime ac" dogru uca gidiyor mu
 * ve — en onemlisi — kullaniciya <b>teslim edildi</b> gibi yanlis bir kesinlik veriliyor mu?
 * Teslim asenkrondur; ekran bunu soylemek zorundadir.
 * </p>
 */
const MESSAGE_ID = 'd0000000-0000-0000-0000-000000000001';

function deadLetter(overrides: Partial<OutboxDeadLetterItem> = {}): OutboxDeadLetterItem {
  return {
    messageId: MESSAGE_ID,
    sequence: 4211,
    eventType: 'BankOps.Shared.Contracts.Approval.ApprovalGrantedIntegrationEvent',
    sourceModule: 'Approval',
    correlationId: '0HN9TEST0001',
    occurredAtUtc: '2026-03-15T10:00:00Z',
    attemptCount: 8,
    lastError: 'InvalidOperationException: Hedef hesap bulunamadı.',
    payload: '{"approvalRequestId":"11111111-1111-1111-1111-111111111111"}',
    ...overrides,
  };
}

function page(overrides: Partial<OutboxDeadLetterPage> = {}): OutboxDeadLetterPage {
  return {
    totalCount: 1,
    pendingCount: 0,
    items: [deadLetter()],
    ...overrides,
  };
}

/**
 * Yol eslesmesi `url.includes(...)` ile yapildigi icin SIRA onemli:
 * `/requeue` daha genel olan liste yolundan once gelmeli.
 */
function stubRoutes(listBody: OutboxDeadLetterPage, requeue?: { status: number; body?: unknown }) {
  return stubFetchRoutes({
    '/requeue': requeue ?? {
      status: 200,
      body: {
        messageId: MESSAGE_ID,
        eventType: 'BankOps.Shared.Contracts.Approval.ApprovalGrantedIntegrationEvent',
        sourceModule: 'Approval',
        previousAttemptCount: 8,
        previousError: 'InvalidOperationException: Hedef hesap bulunamadı.',
        requeuedAtUtc: '2026-03-15T11:00:00Z',
      },
    },
    '/operations/outbox/dead-letters': { status: 200, body: listBody },
  });
}

describe('OutboxPage — dead letter görünürlüğü', () => {
  it('düşen mesaj kaynak modülü, deneme sayısı ve son hatasıyla listelenir', async () => {
    stubRoutes(page());

    render(<OutboxPage />);

    expect(await screen.findByText('ApprovalGrantedIntegrationEvent')).toBeInTheDocument();
    expect(screen.getByText('Approval')).toBeInTheDocument();
    expect(screen.getByText('8')).toBeInTheDocument();
    expect(screen.getByText(/Hedef hesap bulunamadı/)).toBeInTheDocument();
  });

  it('detay açıldığında korelasyon kimliği ve payload gösterilir', async () => {
    stubRoutes(page());

    render(<OutboxPage />);
    const user = userEvent.setup();

    await user.click(await screen.findByRole('button', { name: 'Detay' }));

    // Korelasyon kimligi olmadan operator, dusen olayi doguran istegi audit'te bulamaz.
    expect(screen.getByText('0HN9TEST0001')).toBeInTheDocument();
    expect(screen.getByText(/11111111-1111-1111-1111-111111111111/)).toBeInTheDocument();
  });

  it('kuyruk temizken bekleyen sayacı da gösterilir ve boş durum bildirilir', async () => {
    stubRoutes(page({ totalCount: 0, pendingCount: 0, items: [] }));

    render(<OutboxPage />);

    expect(
      await screen.findByText('Teslim edilemeyen olay yok — modül iletişimi sağlıklı.'),
    ).toBeInTheDocument();
    expect(screen.getByText('Kuyrukta bekleyen')).toBeInTheDocument();
  });
});

describe('OutboxPage — yeniden teslime açma', () => {
  it('doğru uca POST atar ve teslimin ASENKRON olduğunu söyler', async () => {
    const { calls } = stubRoutes(page());

    render(<OutboxPage />);
    const user = userEvent.setup();

    await user.click(await screen.findByRole('button', { name: 'Yeniden teslime ac' }));

    await waitFor(() =>
      expect(
        calls.some(
          (c) =>
            c.url === `/api/v1/operations/outbox/dead-letters/${MESSAGE_ID}/requeue` &&
            c.init.method === 'POST',
        ),
      ).toBe(true),
    );

    // "Teslim edildi" demek yalan olurdu: mesaj yalnizca kuyruga geri konur.
    const notice = await screen.findByText(/yeniden teslime açıldı/);
    expect(notice).toHaveTextContent('Teslim birkaç saniye içinde denenir');
    expect(screen.queryByText(/teslim edildi/i)).not.toBeInTheDocument();
  });

  it('zaten teslim edilmiş mesajda sunucu hatası kodu ile gösterilir', async () => {
    stubRoutes(page(), {
      status: 409,
      body: problemDetails(
        409,
        'batch.outbox.not_dead_lettered',
        'Yalnızca teslim edilemeyen (dead letter) mesajlar yeniden teslime açılabilir.',
      ),
    });

    render(<OutboxPage />);
    const user = userEvent.setup();

    await user.click(await screen.findByRole('button', { name: 'Yeniden teslime ac' }));

    expect(
      await screen.findByText(/Yalnızca teslim edilemeyen .* \(batch\.outbox\.not_dead_lettered\)/),
    ).toBeInTheDocument();
    expect(screen.queryByText(/yeniden teslime açıldı/)).not.toBeInTheDocument();
  });
});
