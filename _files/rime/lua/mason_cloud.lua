-- Automatic cloud candidates use a local worker, never HTTP on Rime's thread.
local M = {}
local json = require('json')
local REFRESH = 0xffd5 -- Private refresh delivered directly to Mason's key sink.
local BADGE = utf8.char(0x2601) .. utf8.char(0x2062)
local excluded = {rj=true, sj=true, xq=true, nl=true}
local TOKEN, WORDS, BLOCKED = 'mason_cloud_token', 'mason_cloud_words', 'mason_cloud_navigated'
local LOCAL_QUALITY = 'mason_cloud_local_quality'

local function cache_path()
  local user = rime_api.get_user_data_dir():gsub('[/\\]+$', '')
  return user:gsub('[/\\][^/\\]+$', '') .. '/日志/云候选'
end

local function eligible(context, code, is_double)
  local segment = context.composition:back()
  return #code >= 3 and #code <= 32
      and (is_double and code:match("^[a-z][a-z;']*$") or
           not is_double and code:match("^[a-z][a-z']*$")
               and code:sub(1,1) ~= 'u' and code:sub(1,1) ~= 'v' and not excluded[code])
      and not context:get_option('ascii_mode') and segment and segment:has_tag('abc')
      and segment.start == 0 and segment._end == #code
end

local function write_request(env, code, cancel, query)
  if cancel then
    local current = io.open(env.cache .. '/request.json', 'rb')
    if not current then return end
    local ok, value = pcall(json.decode, current:read(16384)); current:close()
    if not ok or type(value) ~= 'table' or value.token ~= env.token then return end
  end
  env.sequence = env.sequence + 1
  env.token = env.nonce .. '-' .. tostring(env.sequence)
  local file = io.open(env.cache .. '/request.json', 'wb')
  if not file then return end
  file:write(json.encode({version=1, token=env.token, input=code, query=query, cancel=cancel or false, created=os.time()}))
  file:close()
  if not cancel then env.engine.context:set_property(TOKEN, env.token) end
end

local function changed(context, env)
  if context.input == env.input then return end
  local had_request = env.requested
  env.input, env.words, env.loaded, env.navigated = context.input, nil, nil, false
  context:set_property(TOKEN, '')
  context:set_property(WORDS, '')
  context:set_property(BLOCKED, '')
  local query
  if eligible(context, env.input, env.double_codes ~= nil) then
    if env.double_codes then
      query = env.double.parse(env.input, env.double_codes, true)
    else
      query = env.input
    end
  end
  env.requested = query and #query >= 3 and #query <= 32
  if env.requested then write_request(env, env.input, false, env.double_codes and query or nil)
  elseif had_request then write_request(env, '', true) end
end

local function init(env)
  local config = env.engine.schema.config
  env.enabled = config:get_bool('mason_cloud/enabled') == true
  if not env.enabled then return end
  if config:get_string('mason_shuangpin/codes') then
    env.double = require('mason_shuangpin')
    env.double_codes = env.double.load(config)
  end
  env.cache, env.sequence, env.input = cache_path(), 0, ''
  env.nonce = tostring(env):gsub('[^A-Za-z0-9]', '') .. '-' .. tostring(os.time())
  env.connection = env.engine.context.update_notifier:connect(function(context) changed(context, env) end)
  env.engine.context:set_property(TOKEN, '')
  env.engine.context:set_property(WORDS, '')
  env.engine.context:set_property(BLOCKED, '')
end

local function reply(env, context)
  if not env.enabled or not env.requested or env.navigated
      or not eligible(context, context.input, env.double_codes ~= nil) then return nil end
  local file = io.open(env.cache .. '/reply.json', 'rb'); if not file then return nil end
  local text = file:read(16385); file:close(); if not text or #text > 16384 then return nil end
  local ok, data = pcall(json.decode, text)
  if not ok or type(data) ~= 'table' or data.version ~= 1 or data.input ~= context.input or data.token ~= env.token
      or type(data.words) ~= 'table' or type(data.created) ~= 'number' then return nil end
  local age = os.time() - data.created
  if age < -2 or age > 30 then return nil end
  return data
end

local function process(key, env)
  if not env.enabled or key:release() then return 2 end
  local context, code = env.engine.context, key.keycode
  if code == REFRESH then
    local data = reply(env, context)
    if not data or data.token ~= env.token or data.token == env.loaded or #data.words == 0 then return 2 end
    local first = context:get_selected_candidate()
    local local_quality = ''
    if first and first.start == 0 and first._end == #context.input and first.text ~= context.input then
      local quality = first.quality
      if quality == quality and math.abs(quality) < math.huge then
        local_quality = tostring(quality)
      end
    end
    context:set_property(LOCAL_QUALITY, local_quality)
    env.words, env.loaded = data.words, data.token
    context:set_property(WORDS, json.encode(data.words))
    context:refresh_non_confirmed_composition()
    return 1
  end
  if context.input ~= '' and (code == 0xff52 or code == 0xff54 or code == 0xff55 or code == 0xff56
      or code == 45 or code == 61 or code == 43 or code == 0xffab or code == 0xffad) then
    env.navigated = true
    context:set_property(BLOCKED, '1')
  end
  return 2
end

local function fini(env)
  if env.connection then env.connection:disconnect() end
  if env.requested then write_request(env, '', true) end
end

local function init_translator(env)
  local config = env.engine.schema.config
  env.enabled = config:get_bool('mason_cloud/enabled') == true
  env.is_double = config:get_string('mason_shuangpin/codes') ~= nil
end

local function translate(input, segment, env)
  if not env.enabled then return end
  local context = env.engine.context
  if not eligible(context, context.input, env.is_double) then return end
  local serialized = context:get_property(WORDS)
  if not serialized or serialized == '' then return end
  local ok, words = pcall(json.decode, serialized)
  if not ok or type(words) ~= 'table' then return end
  local local_quality = tonumber(context:get_property(LOCAL_QUALITY))
  local seen, count = {}, 0
  for _, text in ipairs(words) do
    if type(text) == 'string' and text ~= '' and #text <= 192 and not seen[text]
        and not text:find('[%z\1-\31\127]') then
      seen[text], count = true, count + 1
      local candidate = Candidate('mason_cloud', segment.start, segment._end, text, BADGE)
      local quality = 1.01 - count * .01
      if local_quality then
        -- Short pinyin completions can score far below an exact local match.
        -- Leave the current complete local choice first while keeping cloud order.
        quality = math.min(quality, local_quality - count * math.max(1, math.abs(local_quality)) * 1e-8)
      end
      candidate.preedit, candidate.quality = input, quality
      yield(candidate)
      if count == 5 then break end
    end
  end
end

M.processor = {init=init, func=process, fini=fini}
M.translator = {init=init_translator, func=translate}
return M
