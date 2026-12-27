/* Delivery journey of one farm part, shared by the customer and farmer order screens. */
const ShipmentJourney = (() => {
  const esc = (value) => Utils.escapeHtml(String(value ?? ''));

  function render(journeys) {
    return journeys.map((j) => {
      const box = (body) => `
        <div style="border:1px solid #dbe7df; border-radius:10px; padding:12px 14px; margin:8px 0; font-size:13px;">
          <strong>Hành trình vận chuyển</strong>
          <div style="margin-top:4px;">Mã vận đơn: <strong>${esc(j.trackingNumber)}</strong></div>${body}
        </div>`;
      const note = (text) => `
        <div role="note" style="border:1px solid #f1d9a6; background:#fff8e8; border-radius:8px; padding:8px 10px; margin-top:8px;">${text}</div>`;
      if (j.availability === 'NotFound') {
        return box(note('Đơn vị vận chuyển không còn vận đơn này. Vui lòng liên hệ bộ phận hỗ trợ để kiểm tra.'));
      }
      if (j.availability !== 'Ready') {
        return box(note('Chưa lấy được hành trình từ đơn vị vận chuyển. Vui lòng thử lại sau.'));
      }
      const link = /^https?:\/\//i.test(j.trackingUrl || '')
        ? ` · <a href="${esc(j.trackingUrl)}" target="_blank" rel="noopener noreferrer">Tra cứu trên trang của hãng</a>` : '';
      return box(`
        <div style="margin-top:4px;">Đơn vị vận chuyển: ${esc(j.carrierName || '—')} · Mã của hãng: ${j.carrierCode ? `<strong>${esc(j.carrierCode)}</strong>` : 'chưa có'}${link}</div>
        ${j.notSentToCarrier ? note('<strong>Chưa gửi sang đơn vị vận chuyển.</strong> Vận đơn mới được lưu trên Goship, hãng chưa nhận đơn và chưa lấy hàng.') : ''}
        ${j.events.length ? `<ol style="margin:8px 0 0; padding-left:18px;">${j.events.map((e) => `
          <li>${e.occurredAt ? `${esc(Utils.formatDateTime(e.occurredAt))} — ` : ''}<strong>${esc(e.status)}</strong>${e.description ? `: ${esc(e.description)}` : ''}</li>`).join('')}</ol>` : ''}`);
    }).join('');
  }

  /* Fills the container after the page is shown, so a slow carrier never holds back the order itself. */
  async function load(container, sellerOrderId, path = `/seller-orders/${sellerOrderId}/journey`) {
    container.dataset.sellerOrderId = String(sellerOrderId);
    container.innerHTML = '<p class="muted" style="font-size:12px;">Đang tải hành trình vận chuyển…</p>';
    const res = await API.request(path);
    // Another order was opened in the same place meanwhile.
    if (container.dataset.sellerOrderId !== String(sellerOrderId)) return;
    container.innerHTML = res.success ? render(res.data || [])
      : '<p class="muted" style="font-size:12px;">Không tải được hành trình vận chuyển. Vui lòng thử lại sau.</p>';
  }

  return { load, render };
})();
