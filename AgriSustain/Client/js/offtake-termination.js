import { money, request } from './page-ui.js';
import { facts, statusName } from './offtake-ui.js';

export function showTermination(panel, contract, endpoint, farmer, refresh) {
  const t = contract.termination;
  const eligible = ['Active', 'AwaitingDeposit'].includes(contract.status);
  panel.hidden = !eligible && !t;
  if (panel.hidden) { panel.replaceChildren(); return; }
  const pending = t && ['Pending', 'PendingReview'].includes(t.requestStatus);
  const mutual = t?.kind === 'Mutual';
  const info = t ? [
    ['Hình thức', mutual ? 'Theo thỏa thuận' : 'Do vi phạm'],
    ['Người gửi', t.requestedByMe ? 'Bạn' : 'Đối tác'],
    ['Trạng thái', pending ? (mutual ? 'Chờ bên còn lại phản hồi' : 'Chờ Customer Support xét') : statusName(t.requestStatus)],
    ['Lý do', t.reason],
    ...(mutual ? [['Phương án quyết toán', t.settlementTerms], ['Hoàn cho bên mua', money(t.refundAmount)]] : []),
  ] : [];
  const respond = eligible && pending && mutual && !t.requestedByMe;
  const heading = farmer ? '<h3>Chấm dứt hợp đồng</h3>'
    : '<h2 id="termination-request-title">Yêu cầu chấm dứt</h2>';
  panel.innerHTML = heading + (t ? '<dl class="offtake-facts">' + facts(info) + '</dl>' : '')
    + (respond ? '<form><button value="Accept">Chấp nhận quyết toán và chấm dứt</button> <button value="Decline">Từ chối đề nghị</button></form>' : '')
    + (eligible && !pending ? '<form><label>Hình thức <select name="kind"><option value="Mutual">Theo thỏa thuận</option>'
      + (farmer ? '' : '<option value="Breach">Do vi phạm – chuyển Customer Support</option>') + '</select></label>'
      + '<label>Lý do <textarea name="reason" required maxlength="1000"></textarea></label>'
      + '<fieldset><legend>Quyết toán đề xuất</legend><label>Phần đã giao, đã trả và nghĩa vụ còn lại <textarea name="terms" required maxlength="2000"></textarea></label>'
      + '<label>Hoàn cho bên mua (VND) <input name="refund" type="number" min="0" step="1" value="0" required></label></fieldset>'
      + '<fieldset hidden disabled><legend>Bằng chứng vi phạm</legend><input aria-label="Bằng chứng vi phạm" type="file" name="proof" required accept=".jpg,.jpeg,.png,.pdf"></fieldset>'
      + '<button type="submit">Gửi yêu cầu</button></form>' : '') + '<p role="status"></p>';
  const form = panel.querySelector('form');
  if (!form) return;
  const kind = form.elements.kind;
  if (kind) kind.onchange = () => {
    const [settlement, proof] = form.querySelectorAll('fieldset');
    settlement.hidden = settlement.disabled = kind.value !== 'Mutual';
    proof.hidden = proof.disabled = kind.value !== 'Breach';
  };
  form.onsubmit = async event => {
    event.preventDefault();
    if (form.dataset.saving) return;
    const output = panel.querySelector('[role=status]');
    const action = kind?.value || event.submitter?.value;
    if (action === 'Accept' && !window.confirm('Chấm dứt hợp đồng và thực hiện quyết toán đã hiển thị?')) return;
    const data = new FormData(form);
    form.dataset.saving = '1';
    form.querySelectorAll('button').forEach(b => b.disabled = true);
    try {
      let evidenceUrl = null;
      if (action === 'Breach') {
        const upload = new FormData();
        upload.append('file', data.get('proof'));
        evidenceUrl = (await request(endpoint + '/evidence', { method: 'POST', body: upload })).url;
      }
      await request(endpoint + '/termination-requests', { method: 'POST', body: {
        action, requestId: t?.id ?? null, reason: data.get('reason'),
        settlementTerms: data.get('terms'), refundAmount: action === 'Mutual' ? Number(data.get('refund')) : null, evidenceUrl,
      } });
      await refresh();
    } catch (error) { output.textContent = error.message; }
    finally { delete form.dataset.saving; form.querySelectorAll('button').forEach(b => b.disabled = false); }
  };
}
