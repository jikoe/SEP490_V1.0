import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const source = readFileSync(new URL('../js/address-check.js', import.meta.url), 'utf8');
const AddressCheck = new Function(`${source}; return AddressCheck;`)();

const selected = ['Phường Thượng Đình', 'Quận Thanh Xuân', 'Hà Nội'];
const places = ['Quận Cầu Giấy', 'Quận Thanh Xuân', 'Phường Thượng Đình', 'Quận 1', 'Thành phố Hồ Chí Minh', 'Hà Nội', 'Phường Láng Hạ'];

for (const text of ['abc', '12345', '...', 'aaaa 12', 'K12/5']) {
  test(`blocks "${text}"`, () => assert.match(AddressCheck.error(text), /quá sơ sài/));
}
for (const text of ['Số 5', 'Ấp 3', 'Thôn 2', '12 Nguyễn Trãi', 'Cạnh chợ xã', '12 Nguyễn Trãi'.normalize('NFD')]) {
  test(`accepts "${text}"`, () => assert.equal(AddressCheck.error(text), ''));
}
for (const text of ['25 Nguyễn Trãi Cầu Giấy', '25 Nguyễn Trãi, Cầu Giấy', '12 Lê Lợi, Quận 1', '12 Lê Lợi, TP. Hồ Chí Minh']) {
  test(`warns about another area in "${text}"`, () =>
    assert.match(AddressCheck.warning(text, selected, places), /^Bạn ghi/));
}
for (const text of ['25 đường Cầu Giấy', '25 Cầu Giấy', '25 Nguyễn Trãi, Thanh Xuân, Hà Nội', 'Ngõ 5 Láng Hạ']) {
  test(`no warning for "${text}"`, () => assert.equal(AddressCheck.warning(text, selected, places), ''));
}
test('asks for a landmark without a house number', () =>
  assert.match(AddressCheck.warning('Thôn Đông', selected, places), /mốc dễ tìm/));
