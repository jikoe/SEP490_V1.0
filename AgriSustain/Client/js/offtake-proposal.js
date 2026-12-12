import { esc, money, request } from './page-ui.js';
import { badge, byId, date, dateRange, facts, hasBuyerParty, loadBuyerParty, notice, number, termsMarkup, thumbnail } from './offtake-ui.js';
import { readContractTerms, writeContractTerms } from './offtake-terms.js';
import { proposalTemplate } from './offtake-proposal-template.js';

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
const replyDays = form.elements.namedItem('replyDays');
const depositDays = form.elements.namedItem('depositDays');
const todayInVietnam = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Ho_Chi_Minh' });
const articles = byId('proposal-articles');
const addArticle = byId('proposal-add-article');
const customTerms = byId('proposal-custom-terms');
const templateTerms = byId('proposal-template-terms');
const termsMode = byId('proposal-terms-mode');
const panels = [...form.querySelectorAll('[data-step]')];
const steps = [...document.querySelectorAll('.offtake-steps li')];
const params = new URLSearchParams(location.search);
const edit = params.get('edit') || params.get('revision');
const editingExisting = /^\d+$/.test(edit ?? '');
const fieldErrors = new Map();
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
let nextFieldError = 0;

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
  const quantityRange = byId('proposal-quantity-range');
  quantityRange.hidden = !selected;
  quantityRange.textContent = selected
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

function templateText() {
  return writeContractTerms(proposalTemplate({
    product: selected?.name ?? 'Theo thông tin đề xuất',
    quantity: selected && quantity.valueAsNumber > 0
      ? number(quantity.valueAsNumber) + ' ' + selected.unit : 'Theo thông tin đề xuất',
    price: unitPrice.valueAsNumber > 0 && selected
      ? money(unitPrice.valueAsNumber) + '/' + selected.unit : 'Theo thông tin đề xuất',
    delivery: deliveryDate.value ? date(deliveryDate.value) : 'Theo lịch hai bên thống nhất',
    validity: validFrom.value && validUntil.value ? dateRange(validFrom.value, validUntil.value) : 'Theo thời hạn đã chọn',
  }));
}

function renderTemplate() {
  if (!templateTerms.hidden) templateTerms.innerHTML = termsMarkup(templateText(), null);
}

function setTemplateMode(useTemplate) {
  clearFieldErrors(articles);
  customTerms.hidden = customTerms.disabled = useTemplate;
  templateTerms.hidden = !useTemplate;
  termsMode.textContent = useTemplate ? 'Tự soạn điều khoản' : 'Dùng điều khoản mẫu';
  renderTemplate();
}

function clearFieldError(field) {
  const error = fieldErrors.get(field);
  if (!error) return;
  error.remove();
  fieldErrors.delete(field);
  field.removeAttribute('aria-invalid');
  const description = field.getAttribute('aria-describedby').split(' ').filter(id => id !== error.id).join(' ');
  if (description) field.setAttribute('aria-describedby', description);
  else field.removeAttribute('aria-describedby');
}

function clearFieldErrors(container) {
  for (const field of fieldErrors.keys()) {
    if (container.contains(field)) clearFieldError(field);
  }
}

function showFieldError(field, text) {
  const error = document.createElement('small');
  error.className = 'offtake-field-error';
  error.id = 'proposal-error-' + (++nextFieldError);
  error.textContent = text;
  field.after(error);
  field.setAttribute('aria-invalid', 'true');
  field.setAttribute('aria-describedby', [field.getAttribute('aria-describedby'), error.id].filter(Boolean).join(' '));
  fieldErrors.set(field, error);
}

function deadlineErrors() {
  const today = todayInVietnam.format(new Date());
  const replyDue = new Date(today + 'T00:00:00Z');
  replyDue.setUTCDate(replyDue.getUTCDate() + replyDays.valueAsNumber);
  const replyDate = replyDue.toISOString().slice(0, 10);
  const end = date(validUntil.value);
  if (replyDue > validUntil.valueAsDate) {
    return [[replyDays, `Hạn trả lời ${date(replyDate)} vượt quá ngày hết hiệu lực ${end}. Hãy giảm số ngày trả lời hoặc đổi ngày hết hiệu lực.`]];
  }

  // Allow the agreed working days even if both parties only confirm on the response deadline.
  const depositDue = new Date(replyDue);
  for (let days = depositDays.valueAsNumber; days > 0;) {
    depositDue.setUTCDate(depositDue.getUTCDate() + 1);
    if (depositDue.getUTCDay() !== 0 && depositDue.getUTCDay() !== 6) days--;
  }
  const depositDate = depositDue.toISOString().slice(0, 10);
  return depositDue > validUntil.valueAsDate
    ? [[depositDays, `Nếu hai bên xác nhận vào ngày cuối của hạn trả lời, hạn cọc dự kiến ${date(depositDate)} sẽ vượt quá ngày hết hiệu lực ${end}. Hãy giảm số ngày hoặc đổi ngày hết hiệu lực.`]]
    : [];
}

function validateStep(index) {
  const panel = panels[index];
  clearFieldErrors(panel);
  const fields = [...panel.querySelectorAll('input, select, textarea')];
  const errors = fields.filter(field => !field.checkValidity()).map(field => [field, validationMessage(field)]);
  if (index === 1) {
    if (replyDays.checkValidity() && depositDays.checkValidity() && validUntil.checkValidity()) {
      errors.push(...deadlineErrors());
    }
    const empty = missingArticle();
    if (empty && empty.checkValidity()) errors.push([empty, 'Vui lòng nhập tiêu đề và nội dung cho từng điều khoản.']);
  }
  for (const [field, text] of errors) showFieldError(field, text);
  if (!errors.length) return true;
  if (step !== index) showStep(index, false);
  errors[0][0].focus();
  return false;
}

function validationMessage(field) {
  if (field === replyDays) return 'Nhập hạn trả lời từ 1 đến 14 ngày.';
  if (field === depositDays) return 'Nhập hạn cọc từ 1 đến 7 ngày làm việc.';
  if (field.validity.valueMissing) return field.type === 'date' ? 'Chọn ngày.' : 'Điền thông tin này.';
  if (field.type === 'date') {
    if (field.validity.rangeUnderflow) return 'Chọn ngày từ ' + date(field.min) + ' trở đi.';
    if (field.validity.rangeOverflow) return 'Chọn ngày không muộn hơn ' + date(field.max) + '.';
    return 'Chọn ngày hợp lệ.';
  }
  return field.validationMessage;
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
  if (step === 1) renderTemplate();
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
    deliveryTerms: customTerms.disabled ? templateText()
      : writeContractTerms(fields.getAll('articleTitle').map((title, index) => ({ title, body: bodies[index] }))),
    paymentTerms: null,
  };
}

function missingArticle() {
  if (customTerms.disabled) return null;
  return [...articles.querySelectorAll('input, textarea')].find(field => !field.value.trim());
}

async function advance(event) {
  event.preventDefault();
  notice(message, '');
  updateDateLimits();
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
    if (!validateStep(0)) return;
    showStep(1);
    return;
  }
  if (step === 1) {
    if (!validateStep(1)) return;
    const body = readProposal();
    if (body.deliveryTerms.length > 10000) {
      notice(message, 'Tổng nội dung các điều khoản vượt quá 10.000 ký tự. Vui lòng rút gọn.', true);
      return;
    }
    showReview(body);
    return;
  }

  await saveProposal(readProposal(), false);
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
  if (!validateStep(1)) return;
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
        ? asDraft ? 'Chưa thể lưu thay đổi. Vui lòng thử lại.'
          : 'Chưa thể gửi đề xuất. Vui lòng thử lại.' : error.message;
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
    setTemplateMode(false);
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
        if (validateStep(1) && readProposal().deliveryTerms.length <= 10000) {
          showReview(readProposal());
        } else if (step !== 1) {
          showStep(1);
          notice(message, 'Vui lòng kiểm tra điều khoản và thông tin giao hàng, hiệu lực trước khi gửi.', true);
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
  termsMode.hidden = editingExisting;
  setTemplateMode(!editingExisting);
  termsMode.addEventListener('click', () => {
    setTemplateMode(!customTerms.disabled);
    if (!customTerms.disabled) articles.querySelector('input').focus();
  });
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
    clearFieldErrors(article);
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
  form.addEventListener('input', ({ target }) => {
    clearFieldError(target);
    if ([validFrom, validUntil, deliveryDate, replyDays, depositDays].includes(target)) {
      clearFieldError(replyDays);
      clearFieldError(depositDays);
      updateDateLimits();
      renderTemplate();
    }
  });
  quantity.addEventListener('input', updateTotal);
  unitPrice.addEventListener('input', updateTotal);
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
  if (editingExisting) loadDraft();
  else loadCatalog();
}
