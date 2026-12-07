import { request } from './page-ui.js';
import { buyerDepositText, byId, facts, notice, statusName } from './offtake-ui.js';
import { showTermination } from './offtake-termination.js';
import { showBuyerRefunds, showCaseEvidence } from './offtake-workflow-panels.js';

const id = new URLSearchParams(location.search).get('id') ?? '';
const output = byId('termination-notice');
const retry = byId('termination-retry');
const content = byId('termination-content');
const panel = byId('termination-request');
const withdrawal = byId('termination-withdrawal');
const withdrawButton = byId('withdraw-offtake');
const endpoint = '/b2b/contracts/' + encodeURIComponent(id);
let draft = false;

async function load(updated = false) {
  retry.hidden = true;
  content.hidden = true;
  notice(output, 'Đang tải hợp đồng…');
  try {
    const detail = await request(endpoint);
    byId('termination-contract').innerHTML = facts([
      ['Mã hợp đồng', detail.code],
      ['Đối tác', detail.partner],
      ['Trạng thái hợp đồng', statusName(detail.status)],
      ['Tiền cọc', buyerDepositText(detail)],
    ]);
    withdrawal.hidden = !detail.canWithdraw;
    // UC-WB-05: a draft is cancelled at once; a submitted contract needs a reason.
    draft = detail.status === 'Draft';
    byId('withdrawal-reason-field').hidden = draft;
    showTermination(panel, detail, endpoint, () => load(true));
    const evidence = document.createElement('section');
    const refunds = document.createElement('section');
    const old = content.querySelector('[data-offtake-extra]');
    old?.remove();
    const extra = document.createElement('div');
    extra.dataset.offtakeExtra = '';
    extra.append(evidence, refunds);
    content.append(extra);
    if (['Violation', 'Breach'].includes(detail.termination?.kind)) {
      void showCaseEvidence(evidence, detail.termination.id, endpoint + '/evidence');
    }
    if (['Cancelled', 'Terminated'].includes(detail.status)) {
      void showBuyerRefunds(refunds, id);
    }
    byId('termination-unavailable').hidden = !panel.hidden || !withdrawal.hidden
      || detail.status === 'Cancelled';
    content.hidden = false;
    notice(output, updated ? 'Đã cập nhật yêu cầu chấm dứt.' : '');
  } catch (error) {
    const message = error.status === 404 ? 'Không tìm thấy hợp đồng.' : 'Chưa tải được thông tin hợp đồng.';
    notice(output, updated ? 'Đã cập nhật yêu cầu. ' + message : message, true);
    retry.hidden = error.status === 404;
  }
}

if (Auth.requireAuth('WholesaleBuyer')) {
  if (/^[1-9]\d*$/.test(id)) {
    byId('termination-detail-link').href = 'contracts.html?record=' + encodeURIComponent(id);
    retry.addEventListener('click', () => load());
    withdrawButton.addEventListener('click', async () => {
      const field = byId('withdrawal-reason');
      const reason = field.value.trim();
      if (!draft && (!reason || reason.length > 500)) {
        notice(output, 'Vui lòng nhập lý do hủy, tối đa 500 ký tự.', true);
        field.focus();
        return;
      }
      if (!window.confirm('Hủy hợp đồng và dừng xử lý phiên bản hiện tại?')) return;
      withdrawButton.disabled = true;
      try {
        await request(endpoint + '/cancellation', { method: 'POST', body: { reason: draft ? null : reason } });
        await load();
        if (!content.hidden) notice(output, 'Đã hủy hợp đồng.');
      } catch (error) {
        notice(output, error.message, true);
      } finally {
        withdrawButton.disabled = false;
      }
    });
    load();
  } else {
    notice(output, 'Vui lòng chọn hợp đồng từ danh sách Hợp đồng Offtake.', true);
  }
}
