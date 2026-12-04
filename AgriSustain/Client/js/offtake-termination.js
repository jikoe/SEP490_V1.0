import { money, request } from './page-ui.js';
import { facts, statusName } from './offtake-ui.js';

export function showTermination(panel, contract, endpoint, refresh) {
  const t = contract.termination;
  const eligible = ['Active', 'AwaitingDeposit'].includes(contract.status);
  panel.hidden = !eligible && !t;
  if (panel.hidden) { panel.replaceChildren(); return; }
  const pending = t && ['Pending', 'PendingReview'].includes(t.requestStatus);
  const mutual = ['Agreement', 'Mutual'].includes(t?.kind);
  const info = t ? [
    ['Hình thức', mutual ? 'Theo thỏa thuận' : 'Do vi phạm'],
    ['Người gửi', t.requestedByMe ? 'Bạn' : 'Đối tác'],
    ['Trạng thái', pending ? (mutual ? 'Chờ bên còn lại phản hồi' : 'Chờ Customer Support xét') : statusName(t.requestStatus)],
    ['Lý do', t.reason],
    ...(mutual ? [['Phương án quyết toán', t.settlementTerms], ['Hoàn cho bên mua', money(t.refundAmount)]] : []),
    ...(t.decisionReason ? [['Lý do quyết định', t.decisionReason]] : []),
  ] : [];
  const respond = eligible && pending && mutual && !t.requestedByMe;
  const heading = '<h2 id="termination-request-title">Yêu cầu chấm dứt</h2>';
  panel.innerHTML = heading + (t ? '<dl class="offtake-facts">' + facts(info) + '</dl>' : '')
    + (t?.hasEvidence ? '<button type="button" data-termination-evidence>Tải bằng chứng</button>' : '')
    + (pending && t.requestedByMe ? '<button type="button" data-termination-cancel>Rút yêu cầu chấm dứt</button>' : '')
    + (respond ? '<form><label>Lý do phản hồi (bắt buộc khi từ chối) <textarea name="reason" maxlength="500"></textarea></label>'
      + '<div class="offtake-actions"><button type="submit" value="Decline">Từ chối đề nghị</button>'
      + '<button type="submit" value="Accept" class="primary">Chấp nhận quyết toán và chấm dứt</button></div></form>' : '')
    + (eligible && !pending ? '<form><label>Hình thức <select name="kind"><option value="Agreement">Theo thỏa thuận</option>'
      + '<option value="Violation">Do vi phạm – chuyển Customer Support</option></select></label>'
      + '<label>Lý do <textarea name="reason" required maxlength="500"></textarea></label>'
      + '<fieldset><legend>Quyết toán đề xuất</legend><label>Phần đã giao, đã trả và nghĩa vụ còn lại <textarea name="terms" required maxlength="2000"></textarea></label>'
      + '<label>Hoàn cho bên mua (VND) <input name="refund" type="number" min="0" step="1" value="0" required></label></fieldset>'
      + '<fieldset hidden disabled><legend>Bằng chứng vi phạm</legend><input aria-label="Bằng chứng vi phạm" type="file" name="proof" required accept=".jpg,.jpeg,.png,.pdf"></fieldset>'
      + '<button type="submit">Gửi yêu cầu</button></form>' : '') + '<p role="status"></p>';
  const output = panel.querySelector('[role=status]');
  panel.querySelector('[data-termination-evidence]')?.addEventListener('click', async () => {
    try {
      const response = await fetch(CONFIG.API_BASE_URL + endpoint + '/termination/evidence', {
        headers: { Authorization: 'Bearer ' + Auth.getAccessToken() },
      });
      if (!response.ok) throw new Error('Không thể tải bằng chứng.');
      const file = await response.blob();
      const url = URL.createObjectURL(file);
      const link = document.createElement('a');
      link.href = url;
      link.download = 'bang-chung-cham-dut' + ({ 'application/pdf': '.pdf', 'image/png': '.png', 'image/jpeg': '.jpg' }[file.type] ?? '');
      link.click();
      setTimeout(() => URL.revokeObjectURL(url), 60000);
    } catch (error) { output.textContent = error.message; }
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
  const kind = form.elements.kind;
  if (kind) kind.onchange = () => {
    const [settlement, proof] = form.querySelectorAll('fieldset');
    settlement.hidden = settlement.disabled = kind.value !== 'Agreement';
    proof.hidden = proof.disabled = kind.value !== 'Violation';
  };
  form.onsubmit = async event => {
    event.preventDefault();
    if (form.dataset.saving) return;
    const action = kind?.value || event.submitter?.value;
    const data = new FormData(form);
    const reason = String(data.get('reason') ?? '').trim();
    if (action === 'Decline' && !reason) {
      output.textContent = 'Vui lòng nhập lý do từ chối.';
      form.elements.reason.focus();
      return;
    }
    if (action === 'Accept' && !window.confirm('Chấm dứt hợp đồng và thực hiện quyết toán đã hiển thị?')) return;
    form.dataset.saving = '1';
    form.querySelectorAll('button').forEach(b => b.disabled = true);
    try {
      if (respond) {
        if (t.kind === 'Mutual') {
          await request(endpoint + '/termination-requests', { method: 'POST', body: { action, requestId: t.id, reason } });
        } else {
          await request(endpoint + '/termination/decision', { method: 'POST', body: {
            approve: action === 'Accept', reason, requestId: t.id,
          } });
        }
      } else {
        const evidence = [];
        if (action === 'Violation') {
          const upload = new FormData();
          upload.append('file', data.get('proof'));
          evidence.push((await request(endpoint + '/evidence', { method: 'POST', body: upload })).url);
        }
        await request(endpoint + '/termination', { method: 'POST', body: {
          requestKind: action, reason, settlementProposal: data.get('terms'),
          refundAmount: action === 'Agreement' ? Number(data.get('refund')) : null, evidence,
        } });
      }
      await refresh();
    } catch (error) { output.textContent = error.message; }
    finally { delete form.dataset.saving; form.querySelectorAll('button').forEach(b => b.disabled = false); }
  };
}
