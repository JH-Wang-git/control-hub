import json, urllib.request, urllib.error

BASE="http://127.0.0.1:8080"; T="p5n594"
def get(p):
    with urllib.request.urlopen(f"{BASE}{p}?t={T}", timeout=8) as r: return json.loads(r.read().decode())
def put(cfg):
    data = json.dumps(cfg, ensure_ascii=False).encode()
    req = urllib.request.Request(f"{BASE}/api/config?t={T}", data=data, method="PUT",
                                 headers={"Content-Type":"application/json; charset=utf-8"})
    try:
        with urllib.request.urlopen(req, timeout=8) as r: return r.status, r.read().decode()
    except urllib.error.HTTPError as e:
        return e.code, e.read().decode()

cfg = get("/api/config")
test = {
  "id":"fonttest","name":"字体测试","kind":"grid","rows":2,"cols":2,"rowGap":9,"colGap":9,
  "fonts":{"button":{"label":{"size":17,"color":"#ff8800","opacity":80,"bold":True,"italic":True}},
           "slider":{"value":{"size":22,"color":"#00ffcc"}}},
  "widgets":[{"id":"tw1","kind":"clock","row":0,"col":0,"rowSpan":1,"colSpan":2,"align":"rb",
              "fonts":{"value":{"size":40,"color":"#ff0000","italic":True}}}],
  "buttons":[{"id":"tb1","row":1,"col":0,"label":"透明测试","color":"#3b82f6","transparent":True,
              "rowSpan":1,"colSpan":1,"action":{"type":"none"}}]
}
cfg["pages"] = [p for p in cfg["pages"] if p["id"]!="fonttest"] + [test]
st, body = put(cfg)
print("PUT:", st, body[:300])
if st == 200:
    back = get("/api/config")
    p = [x for x in back["pages"] if x["id"]=="fonttest"][0]
    print("fonts:", json.dumps(p.get("fonts"), ensure_ascii=False))
    print("widget:", json.dumps(p["widgets"][0].get("fonts"), ensure_ascii=False), p["widgets"][0].get("align"))
    cfg2 = get("/api/config"); cfg2["pages"]=[x for x in cfg2["pages"] if x["id"]!="fonttest"]; put(cfg2)
    print("cleaned:", [x["id"] for x in get("/api/config")["pages"]])
