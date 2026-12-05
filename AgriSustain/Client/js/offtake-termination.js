import { offtakeWorkflowMessages as workflow } from '../messages/offtake-workflows.js';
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
    + (contract.status === 'Active' && !pending ? '<form><label>Lý do chấm dứt <textarea name="reason" required maxlength="500"></textarea></label>'
      + '<button type="submit" value="Unilateral">' + workflow.termination + '</button></form>' : '') + '<p role="status"></p>';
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
  form.onsubmit = async event => {
    event.preventDefault();
    if (form.dataset.saving) return;
    const action = event.submitter?.value;
    const data = new FormData(form);
    const reason = String(data.get('reason') ?? '').trim();
    if (action === 'Decline' && !reason) {
      output.textContent = 'Vui lòng nhập lý do từ chối.';
      form.elements.reason.focus();
      return;
    }
    if (action === 'Accept' && !window.confirm('Chấm dứt hợp đồng và thực hiện quyết toán đã hiển thị?')) return;
    if (action === 'Unilateral' && !window.confirm(workflow.confirmTermination)) return;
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
        await request(endpoint + '/termination', { method: 'POST', body: { reason } });
      }
      await refresh();
    } catch (error) { output.textContent = error.message; }
    finally { delete form.dataset.saving; form.querySelectorAll('button').forEach(b => b.disabled = false); }
  };
}
