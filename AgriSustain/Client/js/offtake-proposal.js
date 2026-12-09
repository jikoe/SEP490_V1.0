import { esc, money, request } from './page-ui.js';
import { badge, byId, date, dateRange, facts, hasBuyerParty, loadBuyerParty, notice, number, termsMarkup, thumbnail } from './offtake-ui.js';
import { readContractTerms, writeContractTerms } from './offtake-terms.js';

const form = byId('proposal-form');
const message = byId('proposal-notice');
const farmer = byId('proposal-farmer');
const product = byId('proposal-product');
const unit = byId('proposal-unit');
const quantity = form.elements.namedItem('quantity');
const unitPrice = form.elements.namedItem('unitPrice');
const next = byId('proposal-next');
const back = byId('proposal-back');
const save = byId('proposal-save');
const picker = byId('catalog-picker');
const keyword = byId('catalog-keyword');
const catalogResults = byId('catalog-results');
const validFrom = form.elements.namedItem('validFrom');
const validUntil = form.elements.namedItem('validUntil');
const deliveryDate = form.elements.namedItem('deliveryDate');
const todayInVietnam = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Ho_Chi_Minh' });
const articles = byId('proposal-articles');
const addArticle = byId('proposal-add-article');
const panels = [...form.querySelectorAll('[data-step]')];
const steps = [...document.querySelectorAll('.offtake-steps li')];
const params = new URLSearchParams(location.search);
const edit = params.get('edit') || params.get('revision');
let draft;
let editingRevision = false;
let buyerParty;
let catalogRequest;
let catalogPage = 1;
const catalogPages = byId('catalog-pages');
const previousPage = byId('catalog-previous');
const nextPage = byId('catalog-next');

function showCatalog(open) {
  catalogResults.hidden = !open;
  catalogPages.hidden = !open || (previousPage.disabled && nextPage.disabled);
}
let searchTimer;
let selected;
let step = 0;
let submittedBody;
let requestId;

function appendArticle({ title = '', body = '' } = {}) {
  articles.insertAdjacentHTML('beforeend', `
    <fieldset class="offtake-article-input">
      <legend>Điều ${articles.childElementCount + 1}</legend>
      <label>Tiêu đề <input name="articleTitle" type="text" maxlength="10000" required></label>
      <label>Nội dung <textarea name="articleBody" rows="3" maxlength="10000" required></textarea></label>
      <button type="button" data-remove-article>Xóa điều khoản</button>
    </fieldset>`);
  const article = articles.lastElementChild;
  article.querySelector('input').value = title;
  article.querySelector('textarea').value = body;
  return article;
}

function numberArticles() {
  [...articles.children].forEach((article, index) => {
    article.querySelector('legend').textContent = 'Điều ' + (index + 1);
    const remove = article.querySelector('[data-remove-article]');
    remove.hidden = articles.childElementCount === 1;
    remove.setAttribute('aria-label', 'Xóa điều ' + (index + 1));
  });
}

async function showBuyerParty() {
  const note = byId('proposal-buyer-note');
  try {
    buyerParty = await loadBuyerParty();
    byId('proposal-buyer').innerHTML = facts([
      ['Tên doanh nghiệp', buyerParty.name], ['Người đại diện', buyerParty.representative],
      ['Địa chỉ', buyerParty.address], ['Mã số thuế', buyerParty.taxCode],
    ]);
    notice(note, hasBuyerParty(buyerParty) ? '' : 'Vui lòng bổ sung đủ thông tin Bên B trong hồ sơ doanh nghiệp.', true);
  } catch (error) {
    notice(note, 'Không thể tải hồ sơ Bên B. ' + error.message, true);
  }
}

function renderCatalog(products, emptyText = 'Không tìm thấy sản phẩm phù hợp.') {
  catalogResults.replaceChildren();
  for (const item of products) {
    const row = document.createElement('li');
    const button = document.createElement('button');
    button.type = 'button';
    button.textContent = `${item.name} — ${item.farmer} (${item.unit})`;
    button.addEventListener('click', () => {
      updateSummary(item);
      showCatalog(false);
      quantity.focus();
    });
    row.append(button);
    catalogResults.append(row);
  }
  if (!products.length) {
    const row = document.createElement('li');
    row.textContent = emptyText;
    row.setAttribute('role', 'status');
    catalogResults.append(row);
  }
  catalogResults.append(catalogPages);
}

async function loadCatalog(page = 1) {
  catalogRequest?.abort();
  const controller = new AbortController();
  catalogRequest = controller;
  if (form.hidden) notice(message, 'Đang tải sản phẩm…');
  try {
    const data = await request('/b2b/contracts/catalog?' + new URLSearchParams({ keyword: keyword.value.trim(), page }),
      { signal: controller.signal });
    if (controller.signal.aborted) return;
    renderCatalog(data.products);
    catalogPage = page;
    previousPage.disabled = page === 1;
    nextPage.disabled = !data.hasMore;
    byId('catalog-page').textContent = 'Trang ' + page;
    showCatalog(picker.contains(document.activeElement));
    if (data.supportEmail && /^[^\s@?]+@[^\s@?]+\.[^\s@?]+$/.test(data.supportEmail)) {
      byId('proposal-support-link').href = 'mailto:' + data.supportEmail;
      byId('proposal-support').hidden = false;
    }
    if (form.hidden) {
      form.hidden = false;
      notice(message, '');
    }
    return true;
  } catch (error) {
    if (controller.signal.aborted) return;
    if (!form.hidden) {
      renderCatalog([], error.message);
      return;
    }
    notice(message, error.message, true);
    if (error.status !== 403 && !byId('catalog-retry')) {
      const retry = document.createElement('button');
      retry.id = 'catalog-retry';
      retry.textContent = 'Thử lại';
      retry.addEventListener('click', () => { retry.remove(); loadCatalog(); });
      message.after(retry);
    }
  }
}

function updateSummary(current) {
  if (current?.id !== selected?.id || current?.unit !== selected?.unit) {
    quantity.value = '';
    unitPrice.value = '';
  }
  selected = current;
  unit.value = selected?.unit ?? '';
  quantity.disabled = !selected;
  quantity.min = selected?.minimumQuantity ?? 0.001;
  quantity.max = selected?.availableQuantity ?? '';
  byId('proposal-quantity-range').textContent = selected
    ? 'Tối thiểu ' + number(selected.minimumQuantity) + ' ' + selected.unit
      + ' · Năng lực cao nhất của một mùa: ' + number(selected.availableQuantity) + ' ' + selected.unit
      + '. Năng lực có thể thay đổi trước khi nông dân xác nhận.' : '';
  product.value = selected?.name ?? '';
  farmer.value = selected?.farmer ?? '';
  const card = byId('proposal-product-card');
  card.hidden = !selected;
  card.innerHTML = selected ? thumbnail(selected.imageUrl) + '<div><strong>' + esc(selected.name)
    + '</strong><small>Nhà cung cấp ' + esc(selected.farmer) + ' · ' + esc(selected.category)
    + ' · Đơn vị ' + esc(selected.unit) + '</small></div>' : '';
  byId('proposal-price-unit').textContent = selected ? '(VND/' + selected.unit + ')' : '(VND)';
  updateTotal();
}

const goodsValue = () => selected && quantity.valueAsNumber > 0 && unitPrice.valueAsNumber > 0
  ? Math.round(quantity.valueAsNumber * unitPrice.valueAsNumber) : null;

function updateTotal() {
  const total = goodsValue();
  byId('proposal-summary').innerHTML = facts([
    ['Nhà cung cấp', selected?.farmer || 'Chưa chọn'],
    ['Sản phẩm', selected ? selected.name + ' (' + selected.unit + ')' : 'Chưa chọn'],
    ['Tổng giá trị hàng hóa', total == null ? '—' : money(total)],
  ]);
}

function updateDateLimits() {
  validFrom.min = todayInVietnam.format(new Date());
  const earliestDelivery = validFrom.valueAsDate;
  if (earliestDelivery) earliestDelivery.setUTCDate(earliestDelivery.getUTCDate() + 3);
  validUntil.min = deliveryDate.min = earliestDelivery?.toISOString().slice(0, 10) ?? '';
  const start = validFrom.valueAsDate;
  const harvest = selected?.latestHarvest ? new Date(selected.latestHarvest + 'T00:00:00Z') : null;
  if (harvest) harvest.setUTCDate(harvest.getUTCDate() + 60);
  if (start) {
    const month = start.getUTCMonth();
    start.setUTCFullYear(start.getUTCFullYear() + 1);
    if (month !== start.getUTCMonth()) start.setUTCDate(0);
  }
  validUntil.max = [start, harvest].filter(Boolean).map(d => d.toISOString().slice(0, 10)).sort()[0] ?? '';
  deliveryDate.max = validUntil.value;
}

function showStep(index, focus = true) {
  step = index;
  panels.forEach((panel, i) => { panel.hidden = i !== step; });
  steps.forEach((item, i) => {
    if (i === step) item.setAttribute('aria-current', 'step');
    else item.removeAttribute('aria-current');
  });
  next.textContent = step === 2
    ? (editingRevision ? 'Xác nhận và gửi lại' : 'Xác nhận và gửi') : 'Tiếp theo →';
  save.hidden = editingRevision || step !== 2;
  back.hidden = step === 0;
  if (focus) panels[step].querySelector('h2').focus();
}

function readProposal() {
  const fields = new FormData(form);
  const values = Object.fromEntries(fields);
  const bodies = fields.getAll('articleBody');
  return {
    farmerId: selected.farmerId, productId: selected.id,
    quantity: quantity.valueAsNumber,
    unitPrice: unitPrice.valueAsNumber,
    replyDays: Number(values.replyDays), depositDays: Number(values.depositDays),
    validFrom: values.validFrom, validUntil: values.validUntil, deliveryDate: values.deliveryDate,
    deliveryTerms: writeContractTerms(fields.getAll('articleTitle').map((title, index) => ({ title, body: bodies[index] }))),
    paymentTerms: null,
  };
}

function missingArticle() {
  return [...articles.querySelectorAll('input, textarea')].find(field => !field.value.trim());
}

async function advance(event) {
  event.preventDefault();
  notice(message, '');
  updateDateLimits();
  const invalid = [...panels[step].querySelectorAll('input, select, textarea')]
    .find(field => !field.checkValidity());
  if (invalid) {
    invalid.reportValidity();
    return;
  }
  if (step === 0) {
    if (!selected) {
      notice(message, 'Vui lòng chọn sản phẩm trong danh sách tìm kiếm.', true);
      keyword.focus();
      return;
    }
    if (!hasBuyerParty(buyerParty)) {
      notice(message, 'Cần có đầy đủ thông tin Bên B trong hồ sơ doanh nghiệp.', true);
      return;
    }
    showStep(1);
    return;
  }
  const body = readProposal();
  if (step === 1) {
    const empty = missingArticle();
    if (empty) {
      notice(message, 'Vui lòng nhập tiêu đề và nội dung cho từng điều khoản.', true);
      empty.focus();
      return;
    }
    if (body.deliveryTerms.length > 10000) {
      notice(message, 'Tổng nội dung các điều khoản vượt quá 10.000 ký tự. Vui lòng rút gọn.', true);
      return;
    }
    showReview(body);
    return;
  }

  await saveProposal(body, false);
}

function showReview(body) {
  byId('proposal-review').innerHTML = facts([
    ['Bên mua', buyerParty?.name], ['Nhà cung cấp', selected.farmer], ['Sản phẩm', selected.name],
    ['Số lượng', number(body.quantity) + ' ' + selected.unit],
    ['Đơn giá', money(body.unitPrice) + '/' + selected.unit],
    ['Tổng giá trị hàng hóa', money(Math.round(body.quantity * body.unitPrice)) + ' (số lượng × đơn giá)'],
    ['Ngày giao dự kiến', date(body.deliveryDate)],
    ['Hạn phản hồi', body.replyDays + ' ngày sau khi gửi'],
    ['Tiền cọc', draft?.proposal.depositAmount > 0
      ? money(draft.proposal.depositAmount) : 'Chưa đề xuất'],
    ['Hạn cọc nếu có', body.depositDays + ' ngày làm việc sau khi xác nhận, chậm nhất trước ngày giao'],
    ['Hiệu lực', dateRange(body.validFrom, body.validUntil)],
  ]);
  byId('proposal-review-terms').innerHTML = termsMarkup(body.deliveryTerms, body.paymentTerms);
  showStep(2);
}

async function saveProposal(body, asDraft) {
  updateDateLimits();
  const invalidDate = [validFrom, validUntil, deliveryDate].find(field => !field.checkValidity());
  if (invalidDate) {
    showStep(1);
    invalidDate.reportValidity();
    return;
  }
  if (!hasBuyerParty(buyerParty) || missingArticle()) {
    notice(message, 'Vui lòng kiểm tra thông tin Bên B và điền đầy đủ các điều khoản.', true);
    return;
  }
  const serialized = JSON.stringify(body);
  if (submittedBody !== serialized) {
    requestId = draft?.proposal.requestId ?? crypto.randomUUID();
    submittedBody = serialized;
  }
  next.disabled = true;
  back.disabled = true;
  save.disabled = true;
  notice(message, asDraft ? 'Đang lưu bản nháp…' : 'Đang gửi đề xuất…');
  try {
    const newProposalUrl = asDraft ? '/b2b/contracts/drafts' : '/b2b/contracts';
    const url = draft
      ? '/b2b/contracts/' + edit + '/draft/' + draft.version + '?submit=' + !asDraft
      : newProposalUrl;
    const result = await request(url, { method: draft ? 'PUT' : 'POST', body: { ...body, requestId } });
    if (!Number.isSafeInteger(result?.id) || result.id <= 0) {
      notice(message, 'API chưa xác nhận đã lưu. Vui lòng kiểm tra lại danh sách hợp đồng.', true);
      return;
    }
    const outcome = editingRevision ? 'resent' : asDraft ? 'saved' : 'submitted';
    location.href = 'contracts.html?' + outcome + '=' + encodeURIComponent(result.id);
  } catch (error) {
    const draftRouteMissing = asDraft && !draft && [404, 405].includes(error.status);
    const errorMessage = draftRouteMissing
      ? 'API chưa có đường dẫn lưu bản nháp. Hãy khởi động lại API rồi thử lại.'
      : error.status >= 500 || !error.status
        ? 'Chưa thể lưu thay đổi. Vui lòng thử lại.' : error.message;
    notice(message, errorMessage, true);
  } finally {
    next.disabled = false;
    back.disabled = false;
    save.disabled = false;
  }
}

async function loadDraft() {
  notice(message, 'Đang tải đề xuất…');
  try {
    draft = await request('/b2b/contracts/' + edit + '/draft');
    editingRevision = draft.isRejected || draft.revisionChanges != null;
    byId('proposal-title').textContent = 'Chỉnh sửa đề xuất hợp đồng Offtake ' + draft.code;
    byId('proposal-code').value = draft.code;
    byId('proposal-today').value = date(draft.createdAt);
    updateSummary(draft.product);
    articles.replaceChildren();
    for (const article of readContractTerms(draft.proposal.deliveryTerms, draft.proposal.paymentTerms)) appendArticle(article);
    if (!articles.childElementCount) appendArticle({ title: 'Nội dung hợp đồng' });
    numberArticles();
    for (const [name, value] of Object.entries(draft.proposal)) {
      const field = form.elements.namedItem(name);
      if (field && value != null) field.value = value;
    }
    updateDateLimits();
    if (editingRevision) {
      byId('proposal-title').textContent = 'Chỉnh sửa và gửi lại đề xuất Offtake ' + draft.code;
      byId('proposal-description').textContent = 'Cập nhật điều khoản theo yêu cầu của nông dân rồi gửi lại để nông dân xác nhận.';
      byId('proposal-status').innerHTML = 'Trạng thái hợp đồng ' + badge(draft.isRejected ? 'Rejected' : 'Negotiating');
      byId('proposal-amendment-details').innerHTML = facts([
        ...(draft.revisionReason ? [['Lý do', draft.revisionReason]] : []),
        ...(draft.revisionChanges ? [['Nội dung đề nghị', draft.revisionChanges]] : []),
      ]);
      byId('proposal-amendment').hidden = false;
      byId('proposal-cancel').href = 'contracts.html?record=' + edit;
      byId('proposal-send-note').textContent = 'Nông dân sẽ nhận phiên bản mới để xem và xác nhận.';
      picker.hidden = true;
      form.hidden = false;
      notice(message, '');
      return;
    }
    if (await loadCatalog()) {
      if (!selected) {
        notice(message, 'Sản phẩm cũ không còn khả dụng. Vui lòng chọn lại sản phẩm.', true);
      } else if (params.has('review')) {
        byId('proposal-title').textContent = 'Gửi phê duyệt đề xuất Offtake ' + draft.code;
        if (missingArticle() || [...panels[1].querySelectorAll('input, textarea')].some(field => !field.checkValidity())
          || readProposal().deliveryTerms.length > 10000) {
          showStep(1);
          notice(message, 'Vui lòng kiểm tra điều khoản và thông tin giao hàng, hiệu lực trước khi gửi.', true);
        } else {
          showReview(readProposal());
        }
      }
    }
  } catch (error) {
    notice(message, error.message, true);
  }
}

if (Auth.requireAuth('WholesaleBuyer')) {
  appendArticle({ title: 'Nội dung hợp đồng' });
  numberArticles();
  addArticle.addEventListener('click', () => {
    const article = appendArticle();
    numberArticles();
    article.querySelector('input').focus();
  });
  articles.addEventListener('click', event => {
    const button = event.target.closest('[data-remove-article]');
    if (!button || articles.childElementCount === 1) return;
    const article = button.closest('fieldset');
    const nearby = article.nextElementSibling || article.previousElementSibling;
    article.remove();
    numberArticles();
    nearby.querySelector('input').focus();
  });
  showBuyerParty();
  byId('proposal-today').value = new Intl.DateTimeFormat('vi-VN', {
    dateStyle: 'short', timeZone: 'Asia/Ho_Chi_Minh',
  }).format(new Date());
  updateSummary();
  validFrom.value = todayInVietnam.format(new Date());
  updateDateLimits();
  validFrom.addEventListener('input', updateDateLimits);
  quantity.addEventListener('input', updateTotal);
  unitPrice.addEventListener('input', updateTotal);
  validUntil.addEventListener('input', updateDateLimits);
  previousPage.disabled = nextPage.disabled = true;
  previousPage.addEventListener('click', () => loadCatalog(catalogPage - 1));
  nextPage.addEventListener('click', () => loadCatalog(catalogPage + 1));
  keyword.addEventListener('focus', () => showCatalog(Boolean(catalogResults.childElementCount)));
  keyword.addEventListener('input', () => {
    catalogRequest?.abort();
    clearTimeout(searchTimer);
    renderCatalog([], 'Đang tìm sản phẩm…');
    previousPage.disabled = nextPage.disabled = true;
    showCatalog(true);
    searchTimer = setTimeout(loadCatalog, 250);
  });
  picker.addEventListener('focusout', event => {
    if (!picker.contains(event.relatedTarget)) showCatalog(false);
  });
  picker.addEventListener('keydown', event => {
    if (event.key === 'Escape' && !catalogResults.hidden) {
      event.preventDefault();
      keyword.focus();
      showCatalog(false);
    } else if (event.target === keyword && ['Enter', 'ArrowDown'].includes(event.key)) {
      event.preventDefault();
      showCatalog(Boolean(catalogResults.childElementCount));
      catalogResults.querySelector('button')?.focus();
    }
  });
  form.addEventListener('submit', advance);
  save.addEventListener('click', () => saveProposal(readProposal(), true));
  back.addEventListener('click', () => { notice(message, ''); showStep(step - 1); });
  showStep(0, false);
  if (edit && /^\d+$/.test(edit)) loadDraft();
  else loadCatalog();
}
