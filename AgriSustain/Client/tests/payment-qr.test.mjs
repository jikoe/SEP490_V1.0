// UC-RC-03 Pay Retail Order - client component tests of RetailCustomer/payment.html
// (Report 3 §6.3 steps 5, 6, 11, 12, AF2, AF6; live Google Doc version of 11/12/2026). Run: npm test
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { loadPaymentPage, flush, NOW, pageHtml } from './payment-harness.mjs';

const MB = {
  bankName: 'MB Bank', bankBin: '970422', bankShortName: 'MB',
  accountNumber: '0000499456980', accountName: 'CONG TY CP NONG SAN VIET'
};

test('UTC-RC03-02 Transfer content is sanitised and the dynamic SePay QR URL uses the configured account', async () => {
  const page = loadPaymentPage({
    search: '?orderCode=ORD-98231&amount=214500',
    apiGet: async url => (url === '/payment/config' ? MB : null)
  });

  page.run('parseQueryParams(); renderStaticInfo();');
  await page.run('loadBeneficiaryConfig()');

  assert.equal(page.run('transferContent'), 'ORD98231');
  assert.equal(page.elements['info-content'].textContent, 'ORD98231');
  assert.equal(page.elements['qr-image'].src,
    'https://qr.sepay.vn/img?acc=0000499456980&bank=MB&amount=214500&des=ORD98231&template=compact');
  assert.equal(page.elements['qr-image'].style.display, 'block');
  assert.equal(page.elements['info-account-number'].textContent, '0000499456980');
  assert.match(pageHtml, /Chuyển khoản Napas 247/, 'the QR card markup carries the Napas 247 label');
});

test('UTC-RC03-04 Polling sees the paid order, switches to SUCCESS, stops the timers and opens the order after 4 s', async () => {
  const page = loadPaymentPage({
    search: '?orderId=98231&orderCode=ORD-98231&amount=214500',
    apiGet: async url => (url === '/orders/by-code/ORD-98231'
      // Report 3 (live, 11/12) step 10: a paid order is Pending (awaiting farm confirmation);
      // the order detail API reports paymentStatus "Paid" (OrderTrackingRepository).
      ? { orderStatus: 'Pending', paymentStatus: 'Paid' } : null)
  });
  page.run('parseQueryParams(); targetExpiry = Date.now() + 15 * 60 * 1000; startTimer();');
  assert.equal(page.run('status'), 'PENDING');

  page.run('startStatusPolling()');
  await flush();

  const polling = page.timers.find(t => t.kind === 'interval' && t.ms === 3000);
  const countdown = page.timers.find(t => t.kind === 'interval' && t.ms === 1000);
  assert.ok(polling, 'polls every 3 seconds (step 11)');
  assert.deepEqual(page.apiCalls, ['/orders/by-code/ORD-98231']);
  assert.equal(page.run('status'), 'SUCCESS');
  assert.ok(page.cleared.has(polling.id), 'polling stopped');
  assert.ok(page.cleared.has(countdown.id), 'countdown stopped');
  assert.equal(page.elements['qr-success-card'].style.display, 'block');
  assert.equal(page.elements['qr-payment-grid'].style.display, 'none');
  assert.match(page.elements['banner-text'].textContent, /^Thanh toán thành công!/);

  const redirect = page.timers.find(t => t.kind === 'timeout' && t.ms === 4000);
  assert.ok(redirect, 'auto-redirect scheduled after 4 seconds (step 12)');
  await redirect.fn();
  assert.equal(page.location.href, 'orders.html?orderId=98231');
  assert.ok(!page.location.href.startsWith('../'), 'same folder as payment.html');
});

test('UTC-RC03-05 Retry after the countdown expired resumes on the server stock hold, or ends when the hold is over', async () => {
  // Data set 1: the server still holds the stock for 5 more minutes (browser clock ran ahead).
  const holdEnd = new Date(NOW + 5 * 60 * 1000).toISOString();
  const page = loadPaymentPage({
    search: '?orderId=98231&orderCode=ORD-98231&amount=214500',
    apiGet: async () => ({ orderStatus: 'PendingPayment', reservationExpiresAt: holdEnd })
  });
  page.run('parseQueryParams(); status = "EXPIRED"; targetExpiry = Date.now() - 1000;');
  page.element('qr-expired-overlay').style.display = 'flex';

  await page.run('handleRetryPayment()');

  assert.equal(page.run('status'), 'PENDING');
  assert.equal(page.run('targetExpiry'), NOW + 5 * 60 * 1000);
  assert.equal(page.run('timeLeft'), 300);
  assert.equal(page.elements['timer-digits'].textContent, '05:00');
  assert.equal(page.storage.get('order_expiry_ORD-98231'), String(NOW + 5 * 60 * 1000));
  assert.equal(page.elements['qr-expired-overlay'].style.display, 'none');
  assert.match(page.elements['qr-image'].src, /^https:\/\/qr\.sepay\.vn\/img\?/);
  assert.ok(page.timers.some(t => t.kind === 'interval' && t.ms === 1000), 'countdown restarted');
  assert.ok(page.timers.some(t => t.kind === 'interval' && t.ms === 3000), 'status polling restarted');

  // Data set 2: the hold has ended on the server: no new payment window is opened.
  const ended = loadPaymentPage({
    search: '?orderId=98231&orderCode=ORD-98231&amount=214500',
    apiGet: async () => ({ orderStatus: 'Cancelled', reservationExpiresAt: null })
  });
  ended.run('parseQueryParams(); status = "EXPIRED";');
  await ended.run('handleRetryPayment()');
  assert.equal(ended.run('status'), 'HOLD_ENDED');
  assert.doesNotMatch(ended.elements['qr-actions'].innerHTML, /Thử lại thanh toán/);
});

test('UTC-RC03-10 Order code with symbols is cut to the 18-character Napas transfer content', async () => {
  const page = loadPaymentPage({ search: '?orderCode=ORD-2026-X98231-MANGDEN&amount=214500' });

  page.run('parseQueryParams(); renderQrImage();');

  const content = page.run('transferContent');
  assert.equal(content, 'ORD2026X98231MANGD');
  assert.equal(content.length, 18);
  assert.match(page.elements['qr-image'].src, /&des=ORD2026X98231MANGD&/);
});
