// Articles from the supplied offtake sample. The proposal supplies the commercial details.
export function proposalTemplate({ product, quantity, price, delivery, validity }) {
  return [
    {
      title: 'Nội dung hợp đồng',
      body: `Bên A sản xuất và giao bán sản phẩm cho Bên B tiêu thụ. Hai bên thỏa thuận về vốn, công nghệ và kỹ thuật phục vụ sản xuất, nếu có.
Sản phẩm: ${product}. Số lượng: ${quantity}. Đơn giá: ${price}.
Bên A giao sản phẩm theo lịch giao hàng đã thống nhất.`,
    },
    {
      title: 'Yêu cầu về sản xuất sản phẩm',
      body: 'Bên A bảo đảm nguồn gốc và chất lượng sản phẩm, sử dụng hóa chất đúng quy chuẩn và thực hiện thu hoạch theo quy trình đã thỏa thuận. Bên A tổ chức sản xuất đúng tiến độ và tuân thủ các yêu cầu kỹ thuật áp dụng.',
    },
    {
      title: 'Kiểm soát chất lượng sản phẩm sau thu hoạch',
      body: 'Sản phẩm phải đáp ứng tiêu chuẩn chất lượng đã thống nhất. Hai bên đối chiếu tiêu chuẩn kỹ thuật, danh sách sản phẩm, nhãn mác và bao bì khi kiểm tra. Nội dung kiểm tra gồm màu sắc, mùi vị, kích thước, tình trạng sản phẩm, khối lượng theo đơn vị, cách đóng gói, bảo quản và thông tin nhãn.',
    },
    {
      title: 'Yêu cầu về vận chuyển và giao nhận hàng',
      body: `Phương tiện vận chuyển phải đáp ứng điều kiện bảo quản của sản phẩm. Bên A bố trí vận chuyển và kê khai chi phí theo thỏa thuận thanh toán. Hai bên thống nhất địa điểm nhận hàng trước khi giao. Ngày giao dự kiến: ${delivery}.`,
    },
    {
      title: 'Thanh toán',
      body: 'Hai bên thực hiện đặt cọc (nếu có) và thanh toán theo số tiền, các đợt và thời hạn đã thống nhất. Phương thức và thông tin thanh toán được xác nhận trước khi chuyển tiền.',
    },
    {
      title: 'Quyền lợi và nghĩa vụ của các bên',
      body: `Bên A được thanh toán và nhận hỗ trợ sản xuất theo thỏa thuận. Bên A có nghĩa vụ sản xuất đúng tiến độ, đúng quy trình và thực hiện đầy đủ các cam kết.
Bên B được nhận sản phẩm theo thỏa thuận và có nghĩa vụ thanh toán đầy đủ, đúng hạn. Bên B cung cấp vốn, công nghệ hoặc kỹ thuật khi hai bên đã thống nhất nội dung hỗ trợ.`,
    },
    {
      title: 'Hiệu lực của hợp đồng',
      body: `Thời hạn hiệu lực: ${validity}. Khi một điều khoản không thể thực hiện hoặc bị vô hiệu, các điều khoản còn lại vẫn được thực hiện theo quy định áp dụng.`,
    },
    {
      title: 'Điều khoản chung',
      body: 'Hai bên thực hiện hợp đồng theo bộ điều khoản đã xác nhận. Các phụ lục do hai bên cùng xác nhận có giá trị theo thỏa thuận trong hợp đồng.',
    },
  ];
}
