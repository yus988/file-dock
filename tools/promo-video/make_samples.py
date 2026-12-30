"""紹介動画に写す見本のファイルを作る（全部自作の素材から）。使い方: python make_samples.py <promo のフォルダ> <出力のフォルダ>"""
import sys, os, zipfile, io, math, struct, subprocess, shutil, wave
from PIL import Image
P, OUT = sys.argv[1], sys.argv[2]
FF = os.environ['MIRUDOCK_FFMPEG']
EDGE = r'C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe'
os.makedirs(OUT, exist_ok=True)
TEAL, DARK, ORG, YEL, CREAM, WHITE, GRAY = '1FB5A8', '2B3340', 'FF8A3C', 'FFC93C', 'F7F4EC', 'FFFFFF', '8D99A6'

# ---- 画像 ----
cut = {}
for n in ('front', 'front2', 'back', 'explode'):
    im = Image.open(f'{P}/render/cut/{n}.png'); im = im.crop(im.getchannel('A').point(lambda v: 255 if v > 8 else 0).getbbox())
    b = io.BytesIO(); im.save(b, 'PNG'); cut[n] = (b.getvalue(), im.size); im.save(f'{P}/render/cut/{n}-c.png')
shutil.copy(f'{P}/render/photo.jpg', f'{OUT}/完成イメージ.jpg')
im = Image.open(f'{P}/render/photo.jpg'); im.thumbnail((1920, 1280)); b = io.BytesIO(); im.save(b, 'JPEG', quality=90); photo = (b.getvalue(), im.size)

# ---- PowerPoint ----
E = 12700
def esc(s): return s.replace('&', '&amp;').replace('<', '&lt;')
class Slide:
    def __init__(self, bg): self.x = []; self.bg = bg; self.media = []; self.id = 2
    def nid(self): self.id += 1; return self.id
    def shape(self, x, y, w, h, fill, geom='rect', text=None, size=18, color=DARK, bold=True, align='l', anchor='ctr', adj=None, line=None, alpha=None):
        i = self.nid()
        av = f'<a:avLst><a:gd name="adj" fmla="val {adj}"/></a:avLst>' if adj is not None else '<a:avLst/>'
        f = f'<a:solidFill><a:srgbClr val="{fill}">{f"<a:alpha val=\"{alpha}\"/>" if alpha else ""}</a:srgbClr></a:solidFill>' if fill else '<a:noFill/>'
        ln = f'<a:ln w="25400"><a:solidFill><a:srgbClr val="{line}"/></a:solidFill></a:ln>' if line else '<a:ln><a:noFill/></a:ln>'
        body = ''
        for t in (text or '').split('\n'):
            r = f'<a:r><a:rPr lang="ja-JP" sz="{int(size*100)}" b="{int(bold)}"><a:solidFill><a:srgbClr val="{color}"/></a:solidFill><a:latin typeface="BIZ UDPGothic"/><a:ea typeface="BIZ UDPGothic"/></a:rPr><a:t>{esc(t)}</a:t></a:r>' if t else ''
            body += f'<a:p><a:pPr algn="{align}"/>{r}</a:p>'
        self.x.append(f'<p:sp><p:nvSpPr><p:cNvPr id="{i}" name="s{i}"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr><p:spPr><a:xfrm><a:off x="{int(x*E)}" y="{int(y*E)}"/><a:ext cx="{int(w*E)}" cy="{int(h*E)}"/></a:xfrm><a:prstGeom prst="{geom}">{av}</a:prstGeom>{f}{ln}</p:spPr>'
                      f'<p:txBody><a:bodyPr wrap="square" lIns="0" tIns="0" rIns="0" bIns="0" anchor="{anchor}"/><a:lstStyle/>{body}</p:txBody></p:sp>')
    def text(self, x, y, w, h, t, size, color=DARK, bold=True, align='l', anchor='t'): self.shape(x, y, w, h, None, 'rect', t, size, color, bold, align, anchor)
    def pic(self, data, x, y, w, h, ext='png', crop=None):
        i = self.nid(); self.media.append((data, ext)); r = f'rId{len(self.media)+1}'
        c = '<a:srcRect l="{}" t="{}" r="{}" b="{}"/>'.format(*crop) if crop else ''
        self.x.append(f'<p:pic><p:nvPicPr><p:cNvPr id="{i}" name="p{i}"/><p:cNvPicPr/><p:nvPr/></p:nvPicPr><p:blipFill><a:blip r:embed="{r}"/>{c}<a:stretch><a:fillRect/></a:stretch></p:blipFill>'
                      f'<p:spPr><a:xfrm><a:off x="{int(x*E)}" y="{int(y*E)}"/><a:ext cx="{int(w*E)}" cy="{int(h*E)}"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom></p:spPr></p:pic>')
    def picfit(self, key, x, y, h): d, (w0, h0) = cut[key]; self.pic(d, x - h*w0/h0/2, y, h*w0/h0, h)
W, H = 960, 540
s1 = Slide(TEAL)
s1.shape(520, -60, 660, 660, '2CC6B8', 'ellipse'); s1.shape(610, 30, 480, 480, '45D3C6', 'ellipse')
s1.picfit('front', 745, 40, 460)
s1.shape(64, 138, 150, 34, YEL, 'roundRect', '自由工作', 17, DARK, True, 'ctr', adj=50000)
s1.text(64, 192, 520, 160, '卓上ロボットを\nつくろう', 54, WHITE); s1.text(64, 356, 480, 40, '3D プリントでつくる、高さ 16 cm の相棒', 20, WHITE, False)
s2 = Slide(CREAM)
s2.text(64, 46, 800, 60, 'つくり方は 4 ステップ', 40); s2.shape(64, 108, 90, 8, ORG, 'roundRect', adj=50000)
for i, (t, d, c, k) in enumerate((('設計', '形と部品を決める', TEAL, 'front2'), ('印刷', '部品ごとに出力', ORG, None), ('組み立て', 'はめ込むだけ', 'E9B100', 'explode'), ('完成', '机に置いて楽しむ', '5B7CFA', 'front'))):
    x = 64 + i*212
    s2.shape(x, 150, 196, 330, WHITE, 'roundRect', adj=8000); s2.shape(x + 16, 166, 44, 44, c, 'ellipse', str(i + 1), 22, WHITE, True, 'ctr')
    if k: s2.picfit(k, x + 98, 222, 150)
    else:
        for j in range(9): s2.shape(x + 58 + abs(j - 4)*2, 350 - j*13, 80 - abs(j - 4)*4, 9, (ORG if j % 2 else 'FFB27C'), 'roundRect', adj=50000)
        s2.shape(x + 86, 226, 24, 12, DARK, 'rect'); s2.shape(x + 90, 238, 16, 8, GRAY, 'flowChartMerge')
    s2.text(x, 388, 196, 36, t, 26, c, True, 'ctr'); s2.text(x, 430, 196, 30, d, 14.5, DARK, False, 'ctr')
    if i < 3: s2.shape(x + 194, 296, 20, 26, 'C9C4B4', 'rightArrow')
s3 = Slide(DARK)
s3.shape(60, 40, 400, 460, '37414F', 'roundRect', adj=6000); s3.picfit('explode', 260, 54, 432)
s3.text(510, 60, 420, 70, '部品は 33 個', 46, WHITE); s3.shape(510, 130, 90, 8, YEL, 'roundRect', adj=50000)
for i, (t, n, c) in enumerate((('あたま', 14, 'F1EFE8'), ('くび', 3, GRAY), ('どうたい', 6, TEAL), ('うで', 6, ORG), ('あし', 4, '6B7A90'))):
    y = 166 + i*64
    s3.shape(510, y, 390, 52, '37414F', 'roundRect', adj=20000); s3.shape(526, y + 14, 24, 24, c, 'ellipse'); s3.text(566, y, 200, 52, t, 23, WHITE, True, 'l', 'ctr'); s3.text(760, y, 120, 52, f'{n} 個', 23, YEL, True, 'r', 'ctr')
s4 = Slide(CREAM)
s4.text(64, 46, 800, 60, '印刷にかかる時間', 40); s4.shape(64, 108, 90, 8, ORG, 'roundRect', adj=50000)
data = (('あたま', 5.5, TEAL), ('どうたい', 4.0, TEAL), ('うで', 1.5, TEAL), ('あし', 2.0, TEAL), ('小物', 1.7, ORG))
for i, (t, v, c) in enumerate(data):
    x = 100 + i*158; h = v*44
    s4.shape(x, 440 - h, 96, h, c, 'round2SameRect', adj=None); s4.text(x - 30, 440 - h - 38, 156, 32, f'{v:g} 時間', 20, DARK, True, 'ctr'); s4.text(x - 30, 452, 156, 32, t, 20, DARK, True, 'ctr')
s4.shape(80, 440, 800, 3, 'C9C4B4', 'rect')
s4.shape(664, 130, 236, 100, WHITE, 'roundRect', adj=12000); s4.text(664, 142, 236, 28, '合計', 16, GRAY, True, 'ctr'); s4.text(664, 166, 236, 56, '14.7 時間', 34, ORG, True, 'ctr')
s5 = Slide(DARK)
s5.pic(photo[0], 0, 0, W, H, 'jpg', (0, 7812, 0, 7812)); s5.shape(0, 404, W, 136, DARK, 'rect', alpha=72000)
s5.text(64, 424, 800, 56, '完成！ 机の上の、新しい仲間', 38, WHITE); s5.text(64, 484, 800, 30, '次は、目が光るようにする予定', 19, 'D8DEE6', False)
slides = [s1, s2, s3, s4, s5]
NS = 'xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships" xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main"'
HD = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>\n'; RT = 'http://schemas.openxmlformats.org/officeDocument/2006/relationships'
def rels(items): return HD + '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">' + ''.join(f'<Relationship Id="{i}" Type="{RT}/{t}" Target="{g}"/>' for i, t, g in items) + '</Relationships>'
TREE0 = '<p:nvGrpSpPr><p:cNvPr id="1" name=""/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="0" cy="0"/><a:chOff x="0" y="0"/><a:chExt cx="0" cy="0"/></a:xfrm></p:grpSpPr>'
with zipfile.ZipFile(f'{OUT}/紹介スライド.pptx', 'w', zipfile.ZIP_DEFLATED) as z:
    n = len(slides); ct = ''.join(f'<Override PartName="/ppt/slides/slide{i+1}.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.slide+xml"/>' for i in range(n))
    z.writestr('[Content_Types].xml', HD + '<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Default Extension="png" ContentType="image/png"/><Default Extension="jpg" ContentType="image/jpeg"/>'
        '<Override PartName="/ppt/presentation.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml"/><Override PartName="/ppt/slideMasters/slideMaster1.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.slideMaster+xml"/><Override PartName="/ppt/slideLayouts/slideLayout1.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.slideLayout+xml"/><Override PartName="/ppt/theme/theme1.xml" ContentType="application/vnd.openxmlformats-officedocument.theme+xml"/>' + ct + '</Types>')
    z.writestr('_rels/.rels', rels([('rId1', 'officeDocument', 'ppt/presentation.xml')]))
    z.writestr('ppt/presentation.xml', HD + f'<p:presentation {NS}><p:sldMasterIdLst><p:sldMasterId id="2147483648" r:id="rId100"/></p:sldMasterIdLst><p:sldIdLst>' + ''.join(f'<p:sldId id="{256+i}" r:id="rId{i+1}"/>' for i in range(n)) + f'</p:sldIdLst><p:sldSz cx="{W*E}" cy="{H*E}"/><p:notesSz cx="6858000" cy="9144000"/></p:presentation>')
    z.writestr('ppt/_rels/presentation.xml.rels', rels([(f'rId{i+1}', 'slide', f'slides/slide{i+1}.xml') for i in range(n)] + [('rId100', 'slideMaster', 'slideMasters/slideMaster1.xml'), ('rId101', 'theme', 'theme/theme1.xml')]))
    z.writestr('ppt/slideMasters/slideMaster1.xml', HD + f'<p:sldMaster {NS}><p:cSld><p:bg><p:bgPr><a:solidFill><a:srgbClr val="FFFFFF"/></a:solidFill><a:effectLst/></p:bgPr></p:bg><p:spTree>{TREE0}</p:spTree></p:cSld><p:clrMap bg1="lt1" tx1="dk1" bg2="lt2" tx2="dk2" accent1="accent1" accent2="accent2" accent3="accent3" accent4="accent4" accent5="accent5" accent6="accent6" hlink="hlink" folHlink="folHlink"/><p:sldLayoutIdLst><p:sldLayoutId id="2147483649" r:id="rId1"/></p:sldLayoutIdLst></p:sldMaster>')
    z.writestr('ppt/slideMasters/_rels/slideMaster1.xml.rels', rels([('rId1', 'slideLayout', '../slideLayouts/slideLayout1.xml'), ('rId2', 'theme', '../theme/theme1.xml')]))
    z.writestr('ppt/slideLayouts/slideLayout1.xml', HD + f'<p:sldLayout {NS} type="blank"><p:cSld name="白紙"><p:spTree>{TREE0}</p:spTree></p:cSld><p:clrMapOvr><a:masterClrMapping/></p:clrMapOvr></p:sldLayout>')
    z.writestr('ppt/slideLayouts/_rels/slideLayout1.xml.rels', rels([('rId1', 'slideMaster', '../slideMasters/slideMaster1.xml')]))
    col = ''.join(f'<a:{k}><a:srgbClr val="{v}"/></a:{k}>' for k, v in (('dk1', DARK), ('lt1', WHITE), ('dk2', DARK), ('lt2', CREAM), ('accent1', TEAL), ('accent2', ORG), ('accent3', YEL), ('accent4', '5B7CFA'), ('accent5', GRAY), ('accent6', '58D68D'), ('hlink', '0563C1'), ('folHlink', '954F72')))
    fnt = '<a:latin typeface="BIZ UDPGothic"/><a:ea typeface="BIZ UDPGothic"/><a:cs typeface=""/>'; fill = '<a:solidFill><a:schemeClr val="phClr"/></a:solidFill>'; ln = f'<a:ln w="9525">{fill}</a:ln>'; ef = '<a:effectStyle><a:effectLst/></a:effectStyle>'
    z.writestr('ppt/theme/theme1.xml', HD + f'<a:theme {NS} name="robot"><a:themeElements><a:clrScheme name="robot">{col}</a:clrScheme><a:fontScheme name="robot"><a:majorFont>{fnt}</a:majorFont><a:minorFont>{fnt}</a:minorFont></a:fontScheme><a:fmtScheme name="robot"><a:fillStyleLst>{fill*3}</a:fillStyleLst><a:lnStyleLst>{ln*3}</a:lnStyleLst><a:effectStyleLst>{ef*3}</a:effectStyleLst><a:bgFillStyleLst>{fill*3}</a:bgFillStyleLst></a:fmtScheme></a:themeElements></a:theme>')
    m = 0
    for i, s in enumerate(slides):
        rs = [('rId1', 'slideLayout', '../slideLayouts/slideLayout1.xml')]
        for j, (d, ext) in enumerate(s.media): m += 1; z.writestr(f'ppt/media/image{m}.{ext}', d); rs.append((f'rId{j+2}', 'image', f'../media/image{m}.{ext}'))
        z.writestr(f'ppt/slides/slide{i+1}.xml', HD + f'<p:sld {NS}><p:cSld><p:bg><p:bgPr><a:solidFill><a:srgbClr val="{s.bg}"/></a:solidFill><a:effectLst/></p:bgPr></p:bg><p:spTree>{TREE0}{"".join(s.x)}</p:spTree></p:cSld><p:clrMapOvr><a:masterClrMapping/></p:clrMapOvr></p:sld>')
        z.writestr(f'ppt/slides/_rels/slide{i+1}.xml.rels', rels(rs))

# ---- Excel ----
from openpyxl import Workbook
from openpyxl.styles import Font, PatternFill, Alignment, Border, Side
from openpyxl.utils import get_column_letter
wb = Workbook(); ws = wb.active; ws.title = '部品表'
F = lambda **k: Font(name='BIZ UDPGothic', **k); fil = lambda c: PatternFill('solid', fgColor=c); thin = Side(style='thin', color='D5DAE0'); bd = Border(left=thin, right=thin, top=thin, bottom=thin)
ws.merge_cells('A1:G1'); ws['A1'] = '卓上ロボット 部品表'; ws['A1'].font = F(size=18, bold=True, color=WHITE); ws['A1'].fill = fil(TEAL); ws['A1'].alignment = Alignment(vertical='center', indent=1); ws.row_dimensions[1].height = 38
for i, h in enumerate(('No.', '部品', '個数', '色', '素材', '印刷時間', '重さ')): c = ws.cell(2, i + 1, h); c.font = F(size=12, bold=True, color=WHITE); c.fill = fil(DARK); c.alignment = Alignment(horizontal='center', vertical='center'); c.border = bd
ws.row_dimensions[2].height = 26
rows = (('頭', 1, 'ホワイト', 'F1EFE8', 'PLA', 5.5, 96), ('顔パネル', 1, 'ダークグレー', '2B3340', 'PLA', 0.6, 8), ('目', 2, 'シアン', '7DF3FF', 'PLA', 0.1, 1), ('耳', 2, 'オレンジ', 'FF8A3C', 'PLA', 0.4, 7), ('胴体', 1, 'ティール', '1FB5A8', 'PLA', 4.0, 78),
        ('歯車', 1, 'オレンジ', 'FF8A3C', 'PETG', 0.3, 3), ('ボタン', 3, '3 色', 'FFC93C', 'PLA', 0.1, 1), ('腕', 2, 'ティール', '1FB5A8', 'PLA', 1.5, 14), ('足', 2, 'ダークグレー', '2B3340', 'TPU', 2.0, 22), ('アンテナ', 1, 'イエロー', 'FFC93C', 'PLA', 0.2, 2))
for i, (n, q, cn, cc, mt, t, g) in enumerate(rows):
    r = i + 3; ws.row_dimensions[r].height = 24
    for j, v in enumerate((i + 1, n, q, cn, mt, t, g)):
        c = ws.cell(r, j + 1, v); c.font = F(size=12); c.border = bd; c.alignment = Alignment(horizontal='left' if j in (1,) else 'center', vertical='center', indent=1 if j == 1 else 0)
        if i % 2: c.fill = fil('F4F7F8')
    ws.cell(r, 4).fill = fil(cc); ws.cell(r, 4).font = F(size=11, bold=True, color=WHITE if cc in ('2B3340', '1FB5A8') else DARK); ws.cell(r, 6).number_format = '0.0" 時間"'; ws.cell(r, 7).number_format = '0" g"'
r = len(rows) + 3; ws.row_dimensions[r].height = 28
for j, v in enumerate(('', '合計', sum(x[1] for x in rows), '', '', round(sum(x[5] for x in rows), 1), sum(x[1]*x[6] for x in rows))): c = ws.cell(r, j + 1, v); c.font = F(size=13, bold=True); c.fill = fil('FFE9B8'); c.border = bd; c.alignment = Alignment(horizontal='left' if j == 1 else 'center', vertical='center', indent=1 if j == 1 else 0)
ws.cell(r, 6).number_format = '0.0" 時間"'; ws.cell(r, 7).number_format = '0" g"'
for i, w in enumerate((6, 16, 8, 16, 10, 13, 10)): ws.column_dimensions[get_column_letter(i + 1)].width = w
ws.freeze_panes = 'A3'
w2 = wb.create_sheet('予定'); days = ['月', '火', '水', '木', '金', '土', '日']
w2.merge_cells('A1:H1'); w2['A1'] = '製作の予定'; w2['A1'].font = F(size=18, bold=True, color=WHITE); w2['A1'].fill = fil(ORG); w2['A1'].alignment = Alignment(vertical='center', indent=1); w2.row_dimensions[1].height = 38
for j, d in enumerate(['作業'] + days): c = w2.cell(2, j + 1, d); c.font = F(size=12, bold=True, color=WHITE); c.fill = fil(DARK); c.alignment = Alignment(horizontal='center', vertical='center'); c.border = bd
for i, (n, a, z_, cc) in enumerate((('設計', 0, 2, '5B7CFA'), ('印刷', 2, 5, 'FF8A3C'), ('仕上げ', 4, 5, 'E9B100'), ('組み立て', 5, 6, '1FB5A8'), ('撮影', 6, 6, '58D68D'))):
    w2.row_dimensions[i + 3].height = 30; c = w2.cell(i + 3, 1, n); c.font = F(size=13, bold=True); c.border = bd; c.alignment = Alignment(vertical='center', indent=1)
    for j in range(7): c = w2.cell(i + 3, j + 2); c.border = bd; c.fill = fil(cc) if a <= j <= z_ else fil(WHITE)
w2.column_dimensions['A'].width = 16
for j in range(7): w2.column_dimensions[get_column_letter(j + 2)].width = 10
wb.save(f'{OUT}/部品表.xlsx')

# ---- PDF ----
def uri(p): return 'file:///' + p.replace('\\', '/').replace(' ', '%20')
steps = (('1', '足を組む', '脚を足の穴に差し込みます。向きは、つま先が前です。', 'explode'), ('2', '胴体をのせる', '脚を胴体の下の穴に合わせて、奥まで押し込みます。', 'back'), ('3', '腕と頭を付ける', '肩を左右から差し、首、頭の順にのせます。', 'front2'), ('4', '仕上げ', '顔のパネルと歯車を貼って、アンテナを立てたら完成です。', 'front'))
page = lambda body: f'<section>{body}</section>'
cards = [f'<div class="c"><div class="n">{n}</div><div class="t"><h2>{t}</h2><p>{d}</p></div><img src="{uri(P)}/render/cut/{k}-c.png"></div>' for n, t, d, k in steps]
html = f'''<meta charset="utf-8"><style>@page{{size:A4;margin:0}}*{{box-sizing:border-box}}body{{margin:0;font-family:"BIZ UDPGothic";color:#{DARK};-webkit-print-color-adjust:exact}}section{{width:210mm;height:297mm;padding:18mm;page-break-after:always;position:relative;background:#fff}}
.cover{{background:#{TEAL};color:#fff}}.cover h1{{font-size:44pt;margin:14mm 0 4mm;line-height:1.25}}.cover p{{font-size:16pt;margin:0}}.cover img{{position:absolute;left:50%;bottom:22mm;height:165mm;transform:translateX(-50%)}}.tag{{display:inline-block;background:#{YEL};color:#{DARK};font-weight:700;border-radius:99px;padding:2.5mm 7mm;font-size:14pt}}
h1{{font-size:28pt;margin:0 0 9mm;border-left:4mm solid #{ORG};padding-left:5mm}}.cover h1{{border:0;padding:0}}.c{{height:112mm;border-radius:7mm;background:#{CREAM};margin-bottom:8mm;padding:9mm;position:relative}}.n{{width:17mm;height:17mm;border-radius:50%;background:#{ORG};color:#fff;font-size:26pt;font-weight:700;display:grid;place-items:center}}.t{{position:absolute;left:9mm;top:33mm;width:78mm}}h2{{font-size:24pt;margin:0 0 4mm}}.c p{{font-size:14pt;line-height:1.75;margin:0}}.c img{{position:absolute;right:16mm;top:8mm;height:96mm}}</style>
''' + f'<section class="cover"><span class="tag">組み立て説明書</span><h1>卓上ロボット</h1><p>はじめる前に、部品がそろっているか確かめてください。</p><img src="{uri(P)}/render/cut/front-c.png"></section>' + page('<h1>組み立て方（1）</h1>' + cards[0] + cards[1]) + page('<h1>組み立て方（2）</h1>' + cards[2] + cards[3])
open(f'{P}/render/manual.html', 'w', encoding='utf-8').write(html)
subprocess.run([EDGE, '--headless=new', '--disable-gpu', '--no-pdf-header-footer', f'--user-data-dir={os.path.abspath(P)}\\render\\edge', f'--print-to-pdf={os.path.abspath(OUT)}\\組み立て説明書.pdf', uri(P + '/render/manual.html')], capture_output=True, timeout=90)

# ---- 音（起動音: 上がっていく 4 つの音） ----
sr = 44100; N = int(sr*3.2); buf = [0.0]*N
for k, (f, at, ln) in enumerate(((523.25, 0.05, 0.9), (659.25, 0.32, 0.9), (783.99, 0.59, 0.9), (1046.5, 0.88, 2.2))):
    for i in range(int(ln*sr)):
        j = int(at*sr) + i
        if j >= N: break
        t = i/sr; e = min(1, t/0.008)*math.exp(-t*(3.2 if k < 3 else 1.9)); buf[j] += e*(math.sin(2*math.pi*f*t) + 0.35*math.sin(4*math.pi*f*t) + 0.12*math.sin(6*math.pi*f*t))*0.30
with wave.open(f'{OUT}/起動音.wav', 'wb') as w: w.setnchannels(1); w.setsampwidth(2); w.setframerate(sr); w.writeframes(b''.join(struct.pack('<h', int(max(-1, min(1, v))*30000)) for v in buf))

# ---- 動画（印刷のタイムラプス。30 fps で 3 秒）。音は、3D プリンター風の音を作って付ける（1.75 秒で刷り終わり、最後に「チン」） ----
import numpy as np
def printer_sound(path, sr=48000, length=3.0, done=1.75):
    n = int(sr*length); t = np.arange(n)/sr; out = np.zeros(n); rng = np.random.default_rng(7); moves = 14; step = done/moves
    notes = (261.63, 329.63, 392.0, 523.25, 392.0, 329.63, 293.66, 349.23, 440.0, 587.33, 440.0, 349.23, 392.0, 523.25)
    for k in range(moves):                                     # 往復するモーター: 動き出しと止まり際で音程が滑る
        a = int(k*step*sr); m = int(step*0.96*sr); u = np.arange(m)/m; ramp = np.clip(np.minimum(u/0.16, (1 - u)/0.16), 0, 1); f = notes[k]*(0.45 + 0.55*ramp)*(1 + 0.006*np.sin(2*np.pi*36*u*m/sr))
        ph = 2*np.pi*np.cumsum(f)/sr; w = sum(np.sin(ph*h + 0.7*h)/h**1.15 for h in (1, 2, 3, 4, 6, 8)); out[a:a + m] += 0.11*w*np.clip(np.minimum(u/0.05, (1 - u)/0.08), 0, 1)
    fan = np.convolve(rng.standard_normal(n), np.hanning(48)/24, 'same'); out += 0.045*fan*np.clip((done + 0.25 - t)/0.25, 0, 1)
    b = t - done - 0.05; bell = np.where(b > 0, np.exp(-np.maximum(b, 0)*3.8)*np.minimum(1, np.maximum(b, 0)/0.002), 0)
    out += 0.20*bell*(np.sin(2*np.pi*1567.98*b) + 0.42*np.sin(2*np.pi*3135.96*b) + 0.16*np.sin(2*np.pi*4704*b)); out *= np.minimum(1, (length - t)/0.05)
    with wave.open(path, 'wb') as w: w.setnchannels(1); w.setsampwidth(2); w.setframerate(sr); w.writeframes((np.clip(out, -1, 1)*32000).astype('<i2').tobytes())
printer_sound(f'{P}/render/printer.wav')
subprocess.run([FF, '-y', '-loglevel', 'error', '-framerate', '90', '-i', f'{P}/render/print/%04d.png', '-i', f'{P}/render/printer.wav', '-r', '30', '-c:a', 'aac', '-b:a', '160k', '-shortest', '-c:v', 'libx264', '-crf', '14', '-preset', 'slow', '-pix_fmt', 'yuv420p', '-movflags', '+faststart', f'{OUT}/印刷タイムラプス.mp4'], check=True)

# ---- 図面・立体・メモ ----
dxf = open(f'{P}/src/robot.dxf', encoding='cp1252', newline='').read().replace('\r\n', '\n')
def u(s): return ''.join(c if ord(c) < 128 else f'\\U+{ord(c):04X}' for c in s)
hs = [0x9000]
def ent(kind, layer, sub, pairs): hs[0] += 1; return f'  0\n{kind}\n  5\n{hs[0]:X}\n100\nAcDbEntity\n  8\n{layer}\n100\n{sub}\n' + ''.join(f'{a:3d}\n{b}\n' for a, b in pairs)
def line(x1, y1, x2, y2, l='THIN'): return ent('LINE', l, 'AcDbLine', ((10, x1), (20, y1), (30, 0), (11, x2), (21, y2), (31, 0)))
def text(x, y, h, t, rot=0): return ent('TEXT', 'TEXT', 'AcDbText', ((10, x), (20, y), (30, 0), (40, h), (1, u(t)), (50, rot))) + '100\nAcDbText\n'
add = ''
def dim(x1, x2, y, yo, t):
    a = line(x1, yo, x1, y - 2) + line(x2, yo, x2, y - 2) + line(x1, y, x2, y)
    for x, d in ((x1, 1), (x2, -1)): a += line(x, y, x + 3*d, y + 0.9) + line(x, y, x + 3*d, y - 0.9)
    return a + text((x1 + x2)/2 - len(t)*1.3, y + 1.4, 4, t)
def vdim(y1, y2, x, xo, t):
    a = line(xo, y1, x + 2, y1) + line(xo, y2, x + 2, y2) + line(x, y1, x, y2)
    for y, d in ((y1, 1), (y2, -1)): a += line(x, y, x + 0.9, y + 3*d) + line(x, y, x - 0.9, y + 3*d)
    return a + text(x - 1.4, (y1 + y2)/2 - len(t)*1.3, 4, t, 90)
import re
i = dxf.index('ENTITIES'); 
xs = []; ys = []
for m in re.finditer(r'\n 10\n([-\d.]+)\n 20\n([-\d.]+)\n', dxf[i:]):
    x, y = float(m[1]), float(m[2])
    if 90 < x < 165 and 35 < y < 125: xs.append(x); ys.append(y)
x1, x2, y1, y2 = min(xs), max(xs), min(ys), max(ys); print('正面図', x1, x2, y1, y2)
add += dim(x1, x2, y1 - 12, y1 - 1, '106') + vdim(y1, y2, x1 - 12, x1 - 1, '157.5')
add += text(212, 150, 9, '卓上ロボット 三面図') + text(212, 140, 5, '尺度 1:2   単位 mm')
k = dxf.index('  0\nENDSEC', i); dxf = dxf[:k] + add + dxf[k:]
open(f'{OUT}/三面図.dxf', 'w', encoding='cp1252', newline='').write(dxf)
shutil.copy(f'{P}/src/robot2.step', f'{OUT}/ロボット.step'); shutil.copy(os.path.join(os.path.dirname(OUT), '3D モデル', '歯車_組立.stl'), f'{OUT}/歯車.stl')
open(f'{OUT}/製作メモ.md', 'w', encoding='utf-8', newline='\n').write('# 製作メモ\n\n- 積層は **0.2 mm**、充填は 15 %\n- 足だけ柔らかい素材（TPU）にすると、机ですべらない\n\n| 部品 | 色 |\n|---|---|\n| 頭 | ホワイト |\n| 胴体 | ティール |\n\n> 次は目を光らせたい\n')
print(sorted(os.listdir(OUT)))
