"""Regenerate the blank AcroForm with reportlab and pypdf. No Python required on the shop server."""
from pathlib import Path
import io
from reportlab.pdfgen.canvas import Canvas
from reportlab.lib import colors
from reportlab.lib.pagesizes import A4
from reportlab.pdfbase import pdfmetrics as fm
from reportlab.pdfbase.ttfonts import TTFont
from pypdf import PdfReader, PdfWriter
from pypdf.generic import NameObject, TextStringObject, DictionaryObject, NumberObject

folder = Path(__file__).resolve().parents[1] / "Algara.Web/Services/Checkout/Confirmation"
font = folder / "Fonts/NotoSans-Regular.ttf"
fm.registerFont(TTFont("R", str(font)))
buf = io.BytesIO()
c = Canvas(buf, pagesize=A4, invariant=True, lang="bg-BG")
W, H = A4
L, R = 39, W-39
ink, soft = '#2C2823', '#FAF8F5'

def widget(key,desc,x,top,width,height,limit=55,more=False):
    c.acroForm.textfield(name=key,tooltip=desc,x=x,y=H-top-height,width=width,height=height,
        value='',maxlen=limit,fontName='Helvetica',fontSize=11,borderWidth=0,
        fieldFlags='multiline' if more else '',fillColor=colors.HexColor(soft),
        textColor=colors.HexColor(ink),annotationFlags='print')

# The runtime draws all captions, rules, order data and navigation around these fields.
widget('goods','Стоки и количества',L,332,R-L,75,240,True)
widget('received','Дата на получаване',L,449,239,32,28)
widget('sent','Дата на изявлението',311,449,R-311,32,28)
widget('names','Име и фамилия',L,522,R-L,32,73)
widget('address','Адрес на потребителя',L,597,R-L,47,135,True)

def multilingual_form(writer):
    from pypdf.generic import DecodedStreamObject, ArrayObject
    from struct import pack
    N=NameObject
    def dic(**attrs):
        return DictionaryObject({N('/'+k):v for k,v in attrs.items()})
    def obj(item):
        return writer._add_object(item)
    def stream(data,length=False):
        st=DecodedStreamObject();st.set_data(data)
        st=st.flate_encode()
        if length: st[N('/Length1')]=NumberObject(len(data))
        return obj(st)
    def arr(seq):return ArrayObject([NumberObject(round(v)) for v in seq])
    face=fm.getFont("R").face
    ttf=stream(font.read_bytes(),True)
    fontname=N('/NotoSans')
    desc=obj(dic(Type=N('/FontDescriptor'), FontName=fontname,Flags=NumberObject(4),
        FontBBox=arr(face.bbox),ItalicAngle=NumberObject(0),Ascent=NumberObject(round(face.ascent)),
        Descent=NumberObject(round(face.descent)),CapHeight=NumberObject(round(face.capHeight)),
        StemV=NumberObject(80), FontFile2=ttf))
    gid=stream(b''.join(pack('>H',face.charToGlyph.get(i,0)) for i in range(65536)))
    widths=ArrayObject()
    for a,b in [(32,255),(0x400,0x500),(0x2000,0x2122)]:
        widths.append(NumberObject(a)); widths.append(arr([face.getCharWidth(ch) for ch in range(a,b+1)]))
    cmap=b"""/CIDInit /ProcSet findresource begin
12 dict begin begincmap
/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def
/CMapName /Adobe-Identity-UCS def /CMapType 2 def
1 begincodespacerange <0000> <FFFF> endcodespacerange
3 beginbfrange
<0020> <02FF> <0020>
<0370> <052F> <0370>
<2000> <214F> <2000>
endbfrange
endcmap CMapName currentdict /CMap defineresource pop end end"""
    info=dic(Registry=TextStringObject('Adobe'),Ordering=TextStringObject('Identity'),Supplement=NumberObject(0))
    sub=obj(dic(Type=N('/Font'),Subtype=N('/CIDFontType2'),BaseFont=fontname,CIDSystemInfo=info,
        FontDescriptor=desc,CIDToGIDMap=gid,W=widths,DW=NumberObject(1000)))
    cy=obj(dic(Type=N('/Font'),Subtype=N('/Type0'),Encoding=N('/Identity-H'),BaseFont=fontname,
        DescendantFonts=ArrayObject([sub]),ToUnicode=stream(cmap)))
    acro=writer.root_object['/AcroForm']
    acro['/DR']['/Font'][N('/Cy')]=cy
    da=TextStringObject('/Cy 11 Tf 0.17 0.15 0.13 rg')
    acro[N('/DA')]=da
    for field in acro['/Fields']:
        field.get_object()[N('/DA')]=da

c.showPage()
c.save()
buf.seek(0)
writer = PdfWriter(clone_from=PdfReader(buf))
multilingual_form(writer)
writer.write(str(folder / 'WithdrawalFields.pdf'))
