/* ==========================================================================
   AgriSustain - Checks of a typed street address (same rule as RecipientRules.cs)
   error() blocks text no courier can use; warning() only asks the customer to look again.
   ========================================================================== */
const AddressCheck = (() => {
  const VAGUE = 'Địa chỉ quá sơ sài. Vui lòng ghi số nhà và tên đường, hoặc thôn, xóm, ấp (ví dụ: 12 Nguyễn Trãi, Thôn 3).';
  const PREFIX = /^(thành phố|tỉnh|tp\.?|quận|huyện|thị xã|thị trấn|phường|xã)\s+/u;
  // A street may carry the name of a district ("đường Cầu Giấy").
  const STREET = /(đường|phố|ngõ|ngách|hẻm|kiệt|hầm|chợ|cầu|đại lộ|quốc lộ|tỉnh lộ|chung cư|tòa|tòa nhà)$/u;

  const clean = (text) => String(text || '').normalize('NFC').toLowerCase().replace(/\s+/g, ' ').trim();
  const bare = (name) => clean(name).replace(PREFIX, '');

  function error(detail) {
    const text = String(detail || '').trim();
    if (!text) return '';
    const words = text.match(/\p{L}[\p{L}\p{M}]+/gu) || [];
    const usable = words.length > 0 && (words.length > 1 || /\d/.test(text)) && !/(\p{L})\1{3}/iu.test(text);
    return usable ? '' : VAGUE;
  }

  /** The place name when a part of the text names a place, not a street. */
  function names(segment, place) {
    const full = clean(place);
    const name = bare(place);
    if (!name) return false;
    if (segment === full || segment.endsWith(` ${full}`)) return true;
    if (/^\d+$/.test(name)) return false;
    if (segment === name || bare(segment) === name) return true;
    if (!segment.endsWith(` ${name}`)) return false;
    const before = segment.slice(0, -name.length).trim();
    return /\p{L}{2,}$/u.test(before) && !STREET.test(before);
  }

  /** selected: names of the chosen ward, district and province; others: every name the lists offer. */
  function warning(detail, selected = [], others = []) {
    if (!clean(detail) || error(detail)) return '';
    const chosen = selected.filter(Boolean).map(bare);
    const segments = clean(detail).split(/[,;]+/).map((part) => part.trim()).filter(Boolean);
    const conflict = others.filter(Boolean).find((place) => !chosen.includes(bare(place))
      && segments.some((segment) => names(segment, place)
        && !chosen.some((name) => name.endsWith(` ${bare(place)}`))));
    if (conflict) {
      return `Bạn ghi "${conflict}" nhưng đang chọn ${selected.filter(Boolean).join(', ')}. Vui lòng kiểm tra lại để hàng không giao sai nơi.`;
    }
    return /\d/.test(detail) ? '' : 'Chưa có số nhà. Nếu nhà không có số, hãy ghi thêm mốc dễ tìm (ví dụ: cạnh chợ, đối diện trường học).';
  }

  return { error, warning };
})();
