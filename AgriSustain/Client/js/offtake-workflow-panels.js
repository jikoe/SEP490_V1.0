import { esc, localTime, money, request, showNotice } from './page-ui.js';
import { offtakeWorkflowMessages as m } from '../messages/offtake-workflows.js';
import { supportOfftakeMessages as support } from '../messages/support-offtake.js';

export async function showCaseEvidence(panel, id, uploadPath) {
  panel.replaceChildren();
  if (!id) return;
  const container = document.createElement('div');
  panel.append(container);
  const endpoint = '/offtake/termination/' + encodeURIComponent(id) + '/evidence';
  try {
    const result = await request(endpoint);
    const open = ['Pending', 'PendingReview', 'WaitingEvidence'].includes(result.status);
    const pending = result.entries.filter(item =>
      item.requestedParty === result.party && !item.answered && Date.parse(item.dueAt) > Date.now());
    const line = item => '<li>' + esc(support.parties[item.party]) + ' · ' + esc(item.note)
      + (item.dueAt ? ' · ' + esc(localTime(item.dueAt)) : '')
      + (item.hasFile ? ' <button type="button" data-proof="' + esc(item.id) + '">'
        + esc(m.evidenceFile) + '</button>' : '') + '</li>';
    container.innerHTML = '<h3>TERM-' + esc(id) + ' · ' + esc(support.requestStatus[result.status] || '—')
      + '</h3>' + (result.hasInitialEvidence
        ? '<button type="button" data-proof="0">' + esc(m.initialEvidence) + '</button>' : '')
      + '<ul>' + result.entries.map(line).join('') + '</ul>'
      + (open ? '<form><label>Yêu cầu bổ sung <select name="response">'
        + '<option value="">Tự bổ sung bằng chứng</option>'
        + pending.map(x => '<option value="' + esc(x.id) + '">' + esc(x.note) + '</option>').join('')
        + '</select></label><label>Giải trình <textarea name="note" maxlength="1000" required></textarea></label>'
        + '<label>Tệp bằng chứng <input name="file" type="file" accept=".jpg,.jpeg,.png,.pdf" required></label>'
        + '<button type="submit">' + esc(m.supplement) + '</button></form>' : '')
      + '<p role="status" hidden></p>';
    const notice = container.querySelector('[role="status"]');
    container.addEventListener('click', async event => {
      const button = event.target.closest('[data-proof]');
      if (!button) return;
      // Evidence opens inline in a new tab instead of being downloaded.
      const viewer = window.open('', '_blank');
      try {
        const response = await fetch(CONFIG.API_BASE_URL + endpoint + '/' + button.dataset.proof, {
          headers: { Authorization: 'Bearer ' + Auth.getAccessToken() },
          cache: 'no-store',
        });
        if (!response.ok) throw new Error(m.evidenceUnavailable);
        const url = URL.createObjectURL(await response.blob());
        if (viewer) viewer.location.href = url;
        else window.open(url, '_blank');
        setTimeout(() => URL.revokeObjectURL(url), 60000);
      } catch (error) {
        viewer?.close();
        showNotice(notice, error.message);
      }
    });
    const form = container.querySelector('form');
    if (!form) return;
    form.addEventListener('submit', async event => {
      event.preventDefault();
      const body = new FormData(form);
      const file = new FormData();
      file.append('file', body.get('file'));
      const button = form.querySelector('button');
      button.disabled = true;
      try {
        const uploaded = await request(uploadPath, { method: 'POST', body: file });
        await request(endpoint, {
          method: 'POST',
          body: {
            note: body.get('note'),
            responseToId: Number(body.get('response')) || null,
            fileUrl: uploaded.url,
          },
        });
        if (container.isConnected) {
          await showCaseEvidence(panel, id, uploadPath);
          const fresh = panel.querySelector('[role="status"]');
          if (fresh) showNotice(fresh, m.evidenceSent, false);
        }
      } catch (error) {
        showNotice(notice, error.message);
      } finally {
        button.disabled = false;
      }
    });
  } catch (error) {
    showNotice(container, error.message);
  }
}

function renderDepositTickets(panel, contractId, listUrl, confirmUrlBase, heading) {
  panel.replaceChildren();
  const section = document.createElement('div');
  panel.append(section);
  return request(listUrl + '?contractId=' + encodeURIComponent(contractId)).then(data => {
    if (!data.items?.length) return;
    section.innerHTML = '<h3>' + esc(heading) + '</h3>' + data.items.map(x => {
      const statusText = (x.status === 'Pending' && x.accountConfirmed ? m.status.Ready : m.status[x.status]) || '—';
      const reminder = x.accountReminderOverdue
        ? ' · ' + m.accountReminderOverdue
        : (!x.accountConfirmed && x.accountConfirmationDueAt
          ? ' · ' + m.accountConfirmationDeadline + ': ' + localTime(x.accountConfirmationDueAt)
          : '');
      return '<p>' + esc(x.code) + ' · ' + esc(money(x.amount)) + ' · ' + esc(statusText)
        + (reminder ? ' <span class="muted">' + esc(reminder) + '</span>' : '')
        + (x.capabilities?.confirmRefundAccount
          ? ' <button type="button" class="btn" data-account="' + esc(x.id) + '">' + esc(m.confirmAccount) + '</button>'
          : '') + '</p>';
    }).join('') + '<p role="status" hidden></p>';
    section.addEventListener('click', async event => {
      const button = event.target.closest('[data-account]');
      if (!button) return;
      button.disabled = true;
      try {
        await request(confirmUrlBase + '/' + button.dataset.account + '/confirm-account', {
          method: 'POST',
        });
        if (section.isConnected) await renderDepositTickets(panel, contractId, listUrl, confirmUrlBase, heading);
      } catch (error) {
        showNotice(section.querySelector('[role="status"]'), error.message);
      } finally {
        button.disabled = false;
      }
    });
  }).catch(error => {
    showNotice(section, error.message);
  });
}

export function showBuyerRefunds(panel, contractId) {
  return renderDepositTickets(
    panel,
    contractId,
    '/b2b/offtake-refunds',
    '/b2b/offtake-refunds',
    'Hoàn tiền cọc cho doanh nghiệp',
  );
}

export function showFarmerDepositPayouts(panel, contractId) {
  return renderDepositTickets(
    panel,
    contractId,
    '/farmer/offtake-deposit-payouts',
    '/farmer/offtake-deposit-payouts',
    m.farmerDepositPayoutsTitle,
  );
}
