import { money, request } from './page-ui.js';
import { facts, number, statusName } from './offtake-ui.js';

const kinds = { Unilateral: 'Chấm dứt đơn phương', Immediate: 'Chấm dứt đơn phương', Agreement: 'Theo thỏa thuận', Mutual: 'Theo thỏa thuận' };

// UC-WB-06: what has and has not been done, shown before the buyer confirms the termination.
function obligations(contract) {
  const unit = contract.lines?.[0]?.unit ?? '';
  const sum = key => (contract.milestones ?? []).reduce((total, item) => total + (item[key] ?? 0), 0);
  const committed = sum('quantity');
  const accepted = sum('accepted');
  const unpaid = (contract.invoices ?? []).filter(item => !['Paid', 'Cancelled'].includes(item.status));
  const disputes = (contract.discrepancies ?? []).filter(item => (item.displayStatus ?? item.status) !== 'Resolved');
  return [
    ['Cam kết', number(committed) + ' ' + unit], ['Đã giao', number(sum('delivered')) + ' ' + unit],
    ['Đã nghiệm thu', number(accepted) + ' ' + unit],
    ['Chưa thực hiện (sẽ giải phóng)', number(Math.max(0, committed - accepted)) + ' ' + unit],
    ['Hóa đơn chưa thanh toán', unpaid.length ? unpaid.map(item => item.number).join(', ') : 'Không có'],
    ['Khiếu nại giao hàng chưa thống nhất', disputes.length ? disputes.map(item => 'DSP-' + item.id).join(', ') : 'Không có'],
    ['Tiền cọc', money(contract.deposit)],
  ];
}

export function showTermination(panel, contract, endpoint, refresh) {
  const t = contract.termination;
  const active = contract.status === 'Active';
  const pending = t && ['Pending', 'PendingReview'].includes(t.requestStatus);
  const mutual = ['Agreement', 'Mutual'].includes(t?.kind);
  const immediate = ['Unilateral', 'Immediate'].includes(t?.kind);
  panel.hidden = !active && !t;
  if (panel.hidden) { panel.replaceChildren(); return; }
  const info = t ? [
    ['Hình thức', kinds[t.kind] ?? 'Do vi phạm'],
    ['Người gửi', t.requestedByMe ? 'Bạn' : 'Đối tác'],
    ['Trạng thái', immediate ? 'Đã chấm dứt' : pending ? (mutual ? 'Chờ bên còn lại phản hồi' : 'Chờ Customer Support xét')
      : statusName(t.requestStatus)],
    ['Lý do', t.reason],
    ...(immediate ? [['Thời điểm chấm dứt', t.resolvedAt ? new Date(t.resolvedAt).toLocaleString('vi-VN') : '—'],
      [t.requestedByMe ? 'Tiền cọc chi cho nông dân' : 'Tiền cọc hoàn cho doanh nghiệp',
        t.refundAmount ? money(t.refundAmount) : 'Chưa phát sinh / chờ thống nhất khiếu nại']] : []),
    ...(mutual ? [['Phương án quyết toán', t.settlementTerms], ['Hoàn cho bên mua', money(t.refundAmount)]] : []),
    ...(t.decisionReason ? [['Lý do quyết định', t.decisionReason]] : []),
  ] : [];
  const respond = active && pending && mutual && !t.requestedByMe;
  const heading = '<h2 id="termination-request-title">Chấm dứt hợp đồng</h2>';
  panel.innerHTML = heading + (t ? '<dl class="offtake-facts">' + facts(info) + '</dl>' : '')
    + (t?.hasEvidence ? '<button type="button" data-termination-evidence>Xem bằng chứng</button>' : '')
    + (pending && t.requestedByMe ? '<button type="button" data-termination-cancel>Rút yêu cầu chấm dứt</button>' : '')
    + (respond ? '<form><label>Lý do phản hồi (bắt buộc khi từ chối) <textarea name="reason" maxlength="500"></textarea></label>'
      + '<div class="offtake-actions"><button type="submit" value="Decline">Từ chối đề nghị</button>'
      + '<button type="submit" value="Accept" class="primary">Chấp nhận quyết toán và chấm dứt</button></div></form>' : '')
    + (active && !respond ? '<form data-immediate><h3>Tóm tắt nghĩa vụ</h3><dl class="offtake-facts">'
      + facts(obligations(contract)) + '</dl>'
      + '<p class="offtake-note">Chấm dứt có hiệu lực ngay khi lưu, không cần nông dân đồng ý. Hệ thống dừng giao mới, '
      + 'giải phóng phần cam kết chưa thực hiện và giữ nguyên lịch sử giao nhận, nghiệm thu, hóa đơn, thanh toán để đối soát. '
      + 'Tiền cọc còn khả dụng được chuyển Finance chi cho nông dân; nếu còn khiếu nại giao hàng chưa thống nhất, '
      + 'phần chi này chờ đến khi hai bên thống nhất.</p>'
      + '<label>Lý do chấm dứt <textarea name="reason" required maxlength="500" rows="3"></textarea></label>'
      + '<div class="offtake-actions"><button type="submit" class="offtake-danger">Chấm dứt hợp đồng</button></div></form>' : '')
    + '<p role="status"></p>';
  const output = panel.querySelector('[role=status]');
  panel.querySelector('[data-termination-evidence]')?.addEventListener('click', async () => {
    // Evidence opens inline in a new tab instead of being downloaded.
    const viewer = window.open('', '_blank');
    try {
      const response = await fetch(CONFIG.API_BASE_URL + endpoint + '/termination/evidence', {
        headers: { Authorization: 'Bearer ' + Auth.getAccessToken() },
      });
      if (!response.ok) throw new Error('Không thể mở bằng chứng.');
      const url = URL.createObjectURL(await response.blob());
      if (viewer) viewer.location.href = url;
      else window.open(url, '_blank');
      setTimeout(() => URL.revokeObjectURL(url), 60000);
    } catch (error) { viewer?.close(); output.textContent = error.message; }
  });
  panel.querySelector('[data-termination-cancel]')?.addEventListener('click', async event => {
    const cancel = event.currentTarget;
    // UC-WB-06: withdraw the buyer's own open request; the contract stays in effect.
    if (!window.confirm('Rút yêu cầu chấm dứt? Hợp đồng tiếp tục theo điều khoản hiện hành.')) return;
    cancel.disabled = true;
    try {
      await request(endpoint + '/termination/cancel', { method: 'POST', body: { requestId: t.id } });
      await refresh();
    } catch (error) { output.textContent = error.message; cancel.disabled = false; }
  });
  const form = panel.querySelector('form');
  if (!form) return;
  form.onsubmit = async event => {
    event.preventDefault();
    if (form.dataset.saving) return;
    const action = form.hasAttribute('data-immediate') ? 'Immediate' : event.submitter?.value;
    const reason = String(new FormData(form).get('reason') ?? '').trim();
    if ((action === 'Immediate' || action === 'Decline') && (!reason || reason.length > 500)) {
      output.textContent = 'Vui lòng nhập lý do, tối đa 500 ký tự.';
      form.elements.reason.focus();
      return;
    }
    if (action === 'Immediate' && !window.confirm('Chấm dứt hợp đồng ngay? Thao tác này có hiệu lực khi lưu và không thể hoàn tác.')) return;
    if (action === 'Accept' && !window.confirm('Chấm dứt hợp đồng và thực hiện quyết toán đã hiển thị?')) return;
    form.dataset.saving = '1';
    form.querySelectorAll('button').forEach(b => b.disabled = true);
    try {
      if (action === 'Immediate') {
        const result = await request(endpoint + '/termination', { method: 'POST', body: { requestKind: 'Unilateral', reason } });
        await refresh();
        output.textContent = result?.message ?? 'Đã chấm dứt hợp đồng.';
      } else {
        // Farmer-initiated agreement: 'Mutual' goes through the shared termination-request flow.
        await request(endpoint + (t.kind === 'Mutual' ? '/termination-requests' : '/termination/decision'), {
          method: 'POST', body: t.kind === 'Mutual' ? { action, requestId: t.id, reason }
            : { approve: action === 'Accept', reason, requestId: t.id },
        });
        await refresh();
      }
    } catch (error) { output.textContent = error.message; }
    finally { delete form.dataset.saving; form.querySelectorAll('button').forEach(b => b.disabled = false); }
  };
}
