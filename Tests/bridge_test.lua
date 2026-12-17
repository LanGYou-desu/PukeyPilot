-- No Unreal, Steam, or user data. All IO for the bridge is in memory.
local db,cb,request,response={},nil,nil,nil
local function obj(c,n,children,text,focus)
    local o={id=n,children=children or {},Text=text}
    function o:GetFName() return {ToString=function() return n end} end
    function o:GetClass() return {GetFName=function() return {ToString=function() return c end} end} end
    function o:IsValid() return true end
    function o:IsVisible() return true end
    function o:IsInViewport() return true end
    function o:HasFocusedDescendants()return false end;function o:HasKeyboardFocus() return focus or false end
    function o:GetChildrenCount() return #self.children end
    function o:GetChildAt(i) return self.children[i+1] end
    return o
end
local dir=arg[1]
function FindAllOf(k) return db[k] end
function LoopInGameThreadWithDelay(ms,f) cb=f end
local open=io.open
io.open=function(path,mode)
    assert(path:match("\\PukeyPilot\\observe%."))
    if mode=="r" then return {read=function() return request end,close=function() end} end
    assert(mode=="wb")
    return {write=function(_,...) response=table.concat({...}) end,close=function() end}
end
dofile("Bridge/main.lua")
local serial=0
local function read(phase)
    serial=serial+1
    request=string.format("%032x",serial)
    cb()
    assert(response:sub(1,33)==request.."\n" and response:sub(-33)=="\n"..request)
    local v=response:sub(34,-34)
    assert(v:match("^(%a+)")==phase,v)
    return v
end
assert(read("outside"))
local function actor(level,limit)
    local a=obj("Actor","player")
    a.DrinkerStatus=obj("Status","stats")
    a.DrinkerStatus.AlcoholCurrent=level
    a.DrinkerStatus.AlcoholMax=limit
    return a
end
local s=obj("BCS_MainGameSubsystem","Game")
s.Player=actor(4,15)
s.Bartender=actor(2,9)
s.CurrentTurn=0
s.DrinkDeck={ForEach=function(_,visit)
    for i,v in ipairs({5,1,1}) do
        local d=obj("Drink","drink")
        d.Alcohol=v
        visit(i,{get=function()return d end})
    end
end}
db.BCS_MainGameSubsystem={s}
local glass=obj("BP_Glass_C","G1")
glass.bIsFocusing=true
glass.bIsOpenedToPlayer=false
glass.DrinkData=obj("Drink","data")
glass.DrinkData.Alcohol=77
local place=obj("BP_GrassPlacementHandler_C","Glass")
function place:GetGlassLeft() return glass end
function place:GetGlassRight() end
function place:GetGlassCenter() end
db.BP_GrassPlacementHandler_C={place}
local sel=obj("BCS_ActorSelectionSubsystem","Select")
function sel:IsSelectionEnabled()return true end
function sel:GetSelectedActor()return glass end
db.BCS_ActorSelectionSubsystem={sel}
local function item(c,n) return obj(c,n,nil,nil,true) end
local function fixture(phase,label,index)
    local hud=item("WB_MainGame_C","HUD")
    local level=item("TextBlock","TextBlock_Level")
    function level:GetFullName()return "World.HUD.RoundTurnCount.TextBlock_Level" end
    function level:GetText()return {ToString=function()return label end} end
    db.TextBlock={level}
    local price=item("TextBlock","Text_TrickCost")
    function price:GetFullName()return "World.Hand.WB_CommonDialogue.Text_TrickCost" end
    function price:GetText()return {ToString=function()return "0" end} end
    db.TextBlock[2]=price
    local widgets={hud}
    if phase=="deal" or phase=="rule" then
        widgets[2]=item("WB_Choise_C","Choice")
        widgets[3]=item("WB_UINavButton_NoImage_C","NavButtonRight")
        widgets[4]=item(phase=="deal" and "WB_MainGame_DrinkDeckBonus_C" or "WB_MainGame_SuggestFamRule_C","Panel")
    elseif phase=="card" or phase=="discard" then
        widgets[2]=item("WB_MainGame_BeforeStart_V2_C","Hand")
        widgets[2].bDiscardMode=phase=="discard"
        widgets[3]=item("WB_MainGame_SkillCard_C","Card_11")
        local d=item("Skill","Data")
        widgets[3].SkillData=d
        d.ItemName={ToString=function() return "查验" end}
        d.RequiredAlcohol=1
        widgets[3].CanSelect=true
    elseif phase=="target" then widgets[2]=item("WB_Common_TrickCancelButton_C","Target") end
    db.UserWidget=widgets
    local v=read(phase)
    assert(v:find("YOU.alcohol=4",1,true) and not v:find("77",1,true) and v:find("focus="))
    assert(v:find(label,1,true))
    if phase=="deal" then assert(v:find("deck=1,1,5",1,true)) end
    local file=assert(open(dir.."/"..index..".txt","wb"))
    file:write(v);file:close()
end
fixture("deal","确认酒组",0)
fixture("card","查验",1)
fixture("target","指定左杯",2)
glass.bIsOpenedToPlayer=true
glass.DrinkData.Alcohol=1
fixture("cup","自己选杯",3)
assert(read("cup"):find("revealed.Left=1",1,true))
fixture("discard","弃牌",4)
fixture("rule","接受规则",5)
s.CurrentTurn=1
fixture("deal","确认下一回合",6)
table.insert(db.UserWidget,item("WB_GameMenu_C","Menu"))
assert(read("blocked"))
table.remove(db.UserWidget)
s.Player.DrinkerStatus.bBusted=true
assert(read("result"))
io.open=open
print("Lua PASS - 99 challenge stages, visible glasses, blocked menu, result")
