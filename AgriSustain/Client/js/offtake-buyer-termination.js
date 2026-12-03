import { request } from './page-ui.js';
import { buyerDepositText, byId, facts, notice, statusName } from './offtake-ui.js';
import { showTermination } from './offtake-termination.js';

const id = new URLSearchParams(location.search).get('id') ?? '';
const output = byId('termination-notice');
const retry = byId('termination-retry');
const content = byId('termination-content');
const panel = byId('termination-request');

async function load(updated = false) {
  retry.hidden = true;
  content.hidden = true;
  notice(output, 'Đang tải hợp đồng…');
  const endpoint = '/b2b/contracts/' + encodeURIComponent(id);
  try {
    const detail = await request(endpoint);
    byId('termination-contract').innerHTML = facts([
      ['Mã hợp đồng', detail.code],
      ['Đối tác', detail.partner],
      ['Trạng thái hợp đồng', statusName(detail.status)],
      ['Tiền cọc', buyerDepositText(detail)],
    ]);
    showTermination(panel, detail, endpoint, false, () => load(true));
    byId('termination-unavailable').hidden = !panel.hidden;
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
    load();
  } else {
    notice(output, 'Vui lòng chọn hợp đồng từ danh sách Hợp đồng Offtake.', true);
  }
}
