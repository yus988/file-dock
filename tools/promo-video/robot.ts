// 見本のロボット（SolidCraft の run_script に渡す）。正面は -Y、単位は mm。
function rbox(name: string, c: number[], s: number[], rv: number, re: number, color: string) {
  solid.box({ length: s[0], width: s[1], height: s[2], center: c, body_name: name, operation: "new", name: name + "_b" });
  const [x, y, z] = c; const [a, b, h] = [s[0] / 2, s[1] / 2, s[2] / 2];
  if (rv > 0) solid.fillet({ body: name, edges: [[x + a, y + b, z], [x - a, y + b, z], [x + a, y - b, z], [x - a, y - b, z]], radius: rv, name: name + "_v" });
  if (re > 0) solid.fillet({ body: name, edges: [[x, y - b, z + h], [x, y - b, z - h]], radius: re, name: name + "_e" });
  appearance.assign({ bodies: [name], color });
}
function panel(name: string, c: number[], s: number[], rc: number, rf: number, color: string) {
  solid.box({ length: s[0], width: s[1], height: s[2], center: c, body_name: name, operation: "new", name: name + "_b" });
  const [x, y, z] = c, a = s[0] / 2, b = s[1] / 2, h = s[2] / 2;
  solid.fillet({ body: name, edges: [[x + a, y, z + h], [x - a, y, z + h], [x + a, y, z - h], [x - a, y, z - h]], radius: rc, name: name + "_v" });
  solid.fillet({ body: name, edges: [[x, y - b, z + h]], radius: rf, name: name + "_e" });
  appearance.assign({ bodies: [name], color });
}
function cyl(name: string, base: number[], d: number, h: number, axis: any, color: string, f = 0) {
  solid.cylinder({ diameter: d, height: h, base, axis, body_name: name, operation: "new", name: name + "_c" });
  if (f > 0) {
    const e: number[][] = [];
    for (const t of [0, h]) {
      if (axis === "Z") e.push([base[0] + d / 2, base[1], base[2] + t]);
      if (axis === "X") e.push([base[0] + t, base[1], base[2] + d / 2]);
      if (axis === "Y") e.push([base[0], base[1] + t, base[2] + d / 2]);
    }
    solid.fillet({ body: name, edges: e, radius: f, name: name + "_f" });
  }
  appearance.assign({ bodies: [name], color });
}
// 球の代わり（角をほとんど丸めた円柱）
const ball = (name: string, c: number[], r: number, color: string) => cyl(name, [c[0], c[1], c[2] - r], 2 * r, 2 * r, "Z", color, r - 0.4);
const TEAL = "#1fb5a8", WHITE = "#f1efe8", DARK = "#2b3340", ORANGE = "#ff8a3c", CYAN = "#7df3ff", GRAY = "#8d99a6", YEL = "#ffc93c";
for (const s of [-1, 1]) {
  rbox(s < 0 ? "右足" : "左足", [s * 17, -4, 6], [25, 36, 12], 9, 3, DARK);
  cyl(s < 0 ? "右脚" : "左脚", [s * 17, 0, 12], 13, 12, "Z", GRAY, 0);
}
rbox("胴体", [0, 0, 46], [64, 44, 46], 14, 5, TEAL);
panel("胸パネル", [0, -22, 48], [40, 5, 27], 5, 1.2, WHITE);
{
  const n = 12, r0 = 7.2, r1 = 9.6, pts: number[][] = [];
  for (let i = 0; i < n; i++) for (const [k, r] of [[-0.32, r0], [-0.2, r1], [0.2, r1], [0.32, r0]] as const) {
    const a = 2 * Math.PI * (i + k) / n;
    pts.push([-8 + r * Math.cos(a), -(48 + r * Math.sin(a))]);
  }
  sketch.create({ plane: "XZ", name: "歯車S", offset: "-27.5 mm" });
  sketch.line({ points: pts, closed: true });
  sketch.circle.center({ center: [-8, -48], radius: 3 });
  sketch.finish({});
  solid.extrude({ sketch: "歯車S", distance: 3.5, operation: "new", body_name: "歯車", name: "歯車E" });
  appearance.assign({ bodies: ["歯車"], color: ORANGE });
}
["#ff5a5f", YEL, "#58d68d"].forEach((c, i) => cyl(`ボタン${i + 1}`, [12, -26.6, 56 - i * 8], 5, 3, "Y", c, 0.8));
for (let i = 0; i < 3; i++) cyl(`首${i + 1}`, [0, 0, 68.6 + i * 2.6], i % 2 ? 20 : 24, 2.6, "Z", i % 2 ? DARK : GRAY, 0);
rbox("頭", [0, 0, 102], [84, 56, 52], 18, 8, WHITE);
panel("顔", [0, -27.5, 101], [60, 6, 33], 9, 1.6, DARK);
for (const s of [-1, 1]) {
  cyl(s < 0 ? "右目" : "左目", [s * 14, -32, 103], 13, 3.5, "Y", CYAN, 1.2);
  cyl(s < 0 ? "右ほほ" : "左ほほ", [s * 24.5, -31, 92.5], 6, 2, "Y", "#ff9aa2", 0.6);
  cyl(s < 0 ? "右耳" : "左耳", [s < 0 ? -49 : 41, 0, 102], 26, 8, "X", ORANGE, 2.2);
  cyl(s < 0 ? "右耳軸" : "左耳軸", [s < 0 ? -52 : 49, 0, 102], 11, 3, "X", GRAY, 0.8);
  cyl(s < 0 ? "右肩" : "左肩", [s < 0 ? -41 : 32, 0, 58], 17, 9, "X", GRAY, 1.5);
  rbox(s < 0 ? "右腕" : "左腕", [s * 45.5, 0, 46], [11, 16, 36], 5, 2.5, TEAL);
  ball(s < 0 ? "右手" : "左手", [s * 45.5, 0, 25], 7.5, ORANGE);
}
rbox("口", [0, -30.6, 91.6], [14, 2, 3.2], 0, 0, CYAN);
cyl("アンテナ台", [0, 0, 127.5], 16, 4, "Z", GRAY, 1);
cyl("アンテナ", [0, 0, 131], 3.4, 17, "Z", GRAY, 0);
ball("アンテナ玉", [0, 0, 151], 6.5, YEL);
// 図面: drawing.create({ standard_views: true, projection: "third", omit_first_sheet_title_block: true, … }) の後、drawing.export で DXF に書く
