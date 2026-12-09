from copy import deepcopy
from html import escape
from pathlib import Path
from xml.etree import ElementTree as ET
import json
import math
import re

from docx import Document
from docx.shared import Inches
from docx.oxml import OxmlElement
from docx.text.paragraph import Paragraph
from PIL import Image, ImageDraw, ImageFont

OUT = Path(__file__).parent
SOURCE = Path("C:/projectSEP_da_sua_cau_truc/Claude outputs")
DESIGNS = json.loads((OUT / "design.json").read_text(encoding="utf-8"))
SCALE = 2
INK = "#202020"
LINE = "#505050"
LIGHT = "#eeeeee"


class Diagram:
    def __init__(self, width, height):
        self.width, self.height = width, height
        self.image = Image.new("RGB", (width * SCALE, height * SCALE), "white")
        self.draw = ImageDraw.Draw(self.image)
        self.model = ET.Element("mxGraphModel", {"grid": "1", "page": "1", "pageWidth": str(width),
                                                "pageHeight": str(height), "pageScale": "1"})
        self.root = ET.SubElement(self.model, "root")
        ET.SubElement(self.root, "mxCell", id="0")
        ET.SubElement(self.root, "mxCell", id="1", parent="0")
        self.next_id = 2

    def cell(self, **args):
        item = ET.SubElement(self.root, "mxCell", id=str(self.next_id), parent="1", **args)
        self.next_id += 1
        return item

    def box(self, x, y, w, h, fill=LIGHT):
        self.draw.rectangle(tuple(int(v*SCALE) for v in (x, y, x+w, y+h)), fill=fill, outline=LINE, width=2)
        c = self.cell(vertex="1", style=f"rounded=0;fillColor={fill};strokeColor={LINE};")
        ET.SubElement(c, "mxGeometry", x=str(x), y=str(y), width=str(w), height=str(h), **{"as": "geometry"})

    def text(self, x, y, w, h, value, size=18, bold=False, center=False):
        style = (f"text;html=1;strokeColor=none;fillColor=none;verticalAlign=middle;spacing=0;"
                 f"fontFamily=Arial;fontSize={size};fontStyle={int(bold)};"
                 f"align={'center' if center else 'left'};")
        c = self.cell(vertex="1", style=style, value=escape(value).replace("\n", "<br>"))
        ET.SubElement(c, "mxGeometry", x=str(x), y=str(y), width=str(w), height=str(h), **{"as": "geometry"})
        font = ImageFont.truetype("C:/Windows/Fonts/" + ("arialbd.ttf" if bold else "arial.ttf"), size*SCALE)
        lines = value.splitlines()
        yy = y*SCALE+(h*SCALE-len(lines)*(size+3)*SCALE)//2
        for row in lines:
            if self.draw.textlength(row, font=font) > w*SCALE+5:
                raise ValueError(f"Label too wide: {row}")
            xx = (x+w/2)*SCALE if center else x*SCALE
            self.draw.text((xx, yy), row, font=font, fill=INK, anchor="mt" if center else "lt")
            yy += (size+3)*SCALE

    def line(self, x1, y1, x2, y2, arrow=False, dashed=False):
        style = ("edgeStyle=orthogonalEdgeStyle;rounded=0;html=1;strokeColor=#505050;"
                 f"endArrow={'block' if arrow else 'none'};dashed={int(dashed)};")
        c = self.cell(edge="1", style=style)
        g = ET.SubElement(c, "mxGeometry", relative="1", **{"as":"geometry"})
        ET.SubElement(g, "mxPoint", x=str(x1), y=str(y1), **{"as":"sourcePoint"})
        ET.SubElement(g, "mxPoint", x=str(x2), y=str(y2), **{"as":"targetPoint"})
        p = tuple(int(v*SCALE) for v in (x1,y1,x2,y2))
        if dashed:
            distance = max(abs(x2-x1), abs(y2-y1))
            for k in range(0, distance, 10):
                a,b=k/distance,min(k+5,distance)/distance
                self.draw.line([(round((x1+(x2-x1)*t)*SCALE),round((y1+(y2-y1)*t)*SCALE)) for t in (a,b)], fill=LINE, width=2)
        else:
            self.draw.line(p, fill=LINE, width=2)
        if arrow:
            direction = 1 if x2 > x1 else -1
            self.draw.polygon([(x2*SCALE,y2*SCALE),((x2-8*direction)*SCALE,(y2-4)*SCALE),
                               ((x2-8*direction)*SCALE,(y2+4)*SCALE)], fill=LINE)


def class_diagram(title, classes, links):
    g = Diagram(1380, 660)
    g.text(32, 24, 1316, 44, title, 25, True)
    for i, (name, *members) in enumerate(classes):
        x,y = 32+(i%3)*456, 105+(i//3)*298
        g.box(x,y,404,202,"#fafafa")
        g.box(x,y,404,38)
        g.text(x+10,y,384,38,name,16,True,True)
        for j, member in enumerate(members):
            g.text(x+12,y+44+j*20,380,20,member,15)
    for a,b in links:
        x,y=32+(a%3)*456,105+(a//3)*298
        if b-a == 1:
            g.line(x+404,y+87,x+456,y+87,True,True)
        else:
            g.line(x+202,y+202,x+202,y+298,False,True)
    return g


def sequence(title, participants, sections, start=1):
    g = Diagram(1640, 150+sum(49+len(rows)*68 for _,rows in sections))
    g.text(24,20,1592,48,title,27,True,True)
    xs=[76,444,812,1180,1548]
    for x, name in zip(xs,participants):
        g.box(x-70,83,140,43)
        g.text(x-70,83,140,43,name,14,True,True)
        g.line(x,126,x,g.height-18,dashed=True)
    y=141
    index=start
    for label, messages in sections:
        g.box(24,y,1592,35)
        g.text(34,y,1572,35,label,18,True)
        y+=47
        for a,b,message in messages:
            lo,hi=sorted([xs[a],xs[b]])
            line=f"{index}. {message}"
            font=ImageFont.truetype("C:/Windows/Fonts/arial.ttf",16*SCALE)
            words=line.split()
            rows=[""]
            for word in words:
                candidate=(rows[-1]+" "+word).strip()
                if font.getlength(candidate)>(hi-lo-22)*SCALE and rows[-1]:
                    rows.append(word)
                else:
                    rows[-1]=candidate
            if len(rows)>3:
                raise ValueError(line)
            g.text(lo+10,y,hi-lo-20,55,"\n".join(rows),16,False,True)
            g.line(xs[a],y+56,xs[b],y+56,True,b<a)
            y+=68
            index+=1
    return g


def file_with_pages(source, out, pages, archives):
    root=ET.parse(source).getroot()
    for old in root.findall("diagram"):
        label=old.get("name","")
        if label in archives:
            old.set("name",label+" [Archive]")
    for key, label, diagram in pages:
        cell=ET.SubElement(root,"diagram",id=f"retail-preorder-report4-{key}",name=label)
        cell.append(deepcopy(diagram.model))
    root.set("pages",str(len(root.findall("diagram"))))
    ET.ElementTree(root).write(out,encoding="utf-8",xml_declaration=True)


def figure_after(anchor, file, replace=False):
    if replace:
        anchor.clear()
        p=anchor
    else:
        element=OxmlElement("w:p")
        anchor._p.addnext(element)
        p=Paragraph(element, anchor._parent)
    with Image.open(file) as im:
        width=min(6.2,8.0*im.width/im.height)
    p.alignment=1
    p.paragraph_format.keep_with_next=False
    p.add_run().add_picture(str(file),width=Inches(width))
    return p


pages={}
exports={}
for key, design in DESIGNS.items():
    if key.endswith("c"):
        title, classes=design
        g=class_diagram(title,classes,[(0,1),(1,2),(0,3),(1,4)] if key=="fc" else [(0,1),(1,2),(1,4),(2,5)])
        exports[key]=[f"{key}.png"]
        g.image.save(OUT/exports[key][0],dpi=(192,192))
        pages[key]=g
    else:
        title, participants, sections=design
        pages[key]=sequence(title,participants,sections)
        exports[key]=[]
        start=1
        for i,section in enumerate(sections,1):
            label=f"{key}-{i}.png"
            sequence(title,participants,[section],start).image.save(OUT/label,dpi=(192,192))
            start += len(section[1])
            exports[key].append(label)

file_with_pages(SOURCE/"Class_Diagram.drawio",OUT/"Class_Diagram.drawio",
                [(k,DESIGNS[k][0],pages[k]) for k in ("fc","rc","hc","cc")],
                {"UC-FAR-05 - Class","UC-FAR-05 - Class (retail pre-order 06/12)","UC-RC-09 - Class"})
file_with_pages(SOURCE/"Sequence_Diagrams.drawio",OUT/"Sequence_Diagrams.drawio",
                [(k,DESIGNS[k][0],pages[k]) for k in ("fs","rs","hs","cs","js")],
                {"UC-FAR-05 - Sequence","UC-FAR-05 - Sequence (retail pre-order 06/12)","UC-RC-09 - Sequence"})

doc=Document(SOURCE/"Report-4_Software_Design_Specification-1.docx")
anchors={}
for p in doc.paragraphs:
    for b in p._p.xpath(".//a:blip"):
        rid=b.get("{http://schemas.openxmlformats.org/officeDocument/2006/relationships}embed")
        target=doc.part.rels[rid].target_ref
        match=re.fullmatch(r"media/image(\d+)\.png",target)
        if match:
            anchors.setdefault(int(match[1]),p)

for key, old, replace in [
    ("rc",9004,True),("rs",9005,True),("fc",9006,True),("fs",9007,True),
    ("hc",141,False),("hs",134,False),("cc",9002,False),("cs",9001,False),("js",9007,False),
]:
    if key=="js":
        target=next(p for p in doc.paragraphs if p.text.strip().startswith("ASP.NET Core hosted workers handle periodic processing."))
    else:
        target=anchors[old]
    for i,file in enumerate(exports[key]):
        target=figure_after(target,OUT/file,replace and i==0)

doc.save(OUT/"Report-4_Software_Design_Specification.docx")
