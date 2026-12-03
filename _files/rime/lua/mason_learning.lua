-- Local raw-code preferences, separate from Rime's phonetic user dictionary.
-- Loaded once per service; append only after a deliberate, complete selection.
local M = {}
local autonomous = require('mason_autonomous')
local stores = {}
local RANK_LIMIT = 64
local marker = utf8.char(0x2063)
local types = {phrase=true, user_phrase=true, sentence=true, table=true,
               mason_correction=true, mason_learned=true, mason_cloud=true}
local portable_keys = {['mason_correction/enabled']=true, ['mason_learning/flexible']=true,
                       ['mason_learning/autonomous']=true, ['mason_input/emoji']=true}

local function portable_options()
  local file = io.open(rime_api.get_user_data_dir() .. '/mason-learning-options.ini', 'rb')
  if not file then return nil end
  local text = file:read(513)
  file:close()
  if not text or #text > 512 then return nil end
  local values = text:gsub('\r\n', '\n'):match('^%[mason%-learning%]\nversion=1\n(.+)\n$')
  if not values then return nil end
  local options, count = {}, 0
  for line in values:gmatch('[^\n]+') do
    local key, value = line:match('^([%w_/]+)=([a-z]+)$')
    if not portable_keys[key] or options[key] ~= nil or (value ~= 'true' and value ~= 'false') then return nil end
    options[key] = value == 'true'
    count = count + 1
  end
  return count == 4 and options or nil
end

function M.option(env, key)
  if env.learning_options == nil then env.learning_options = portable_options() or false end
  if env.learning_options and env.learning_options[key] ~= nil then return env.learning_options[key] end
  return env.engine.schema.config:get_bool(key)
end

local function valid_code(code, schema)
  if type(code) ~= 'string' or #code < 1 or #code > 128 then return false end
  if code:match('^uu[%w]+$') then return false end -- Unseparated uu codes are reserved for symbols.
  if schema == 'mason_sp_mspy' or schema == 'mason_sp_st' then return code:match("^[a-z][a-z;']*$") end
  if schema and schema:match('^mason_sp_') then return code:match("^[a-z][a-z']*$") end
  return code:match("^[a-uw-z][a-z']*$")
end

local function valid_field(value, limit)
  return type(value) == 'string' and #value <= limit
      and not value:find('[%z\1-\31\127]') and utf8.len(value) ~= nil
end

local function warn(store, message)
  if not store.reported then
    store.reported = true
    log.error('Mason selection history: ' .. tostring(message))
  end
end

local function find_entry(store, snapshot)
  local values = store.values[snapshot.scope .. '\t' .. snapshot.code]
  return values and values[snapshot.text]
end

local function add_choice(store, snapshot, source)
  local key = snapshot.scope .. '\t' .. snapshot.code
  local values = store.values[key]
  if not values then values = {}; store.values[key] = values end
  local entry = values[snapshot.text] or {count=0, autonomous=0, text=snapshot.text}
  entry.count = math.min(1000000, entry.count + 1)
  if source == 'autonomous' then entry.autonomous = math.min(1000000, entry.autonomous + 1) end
  entry.last, entry.corrected, entry.preedit = store.serial, snapshot.corrected, snapshot.preedit
  values[snapshot.text] = entry
  return entry
end

local function retract_choice(entry, target, previous, source)
  entry.count = math.max(0, entry.count - 1)
  if source == 'autonomous' then entry.autonomous = math.max(0, entry.autonomous - 1) end
  if entry.last == target then entry.last = previous end
end

local function replay(store, limits)
  local file, err, errno = io.open(store.path, 'rb')
  if not file then return errno == 2, err end
  local active, offset, previous_retraction = {}, 0, nil
  for raw in file:lines('L') do
    if raw:sub(-1) ~= '\n' then break end
    offset = offset + #raw
    local line = raw:gsub('\r?\n$', '')
    local scope, code, text, kind, preedit = line:match(
        '^v1\t([^\t]+)\t([^\t]+)\t([^\t]+)\t([nc])\t([^\t]*)$')
    local source, target, previous
    if not scope then
      scope, code, text, kind, preedit, source = line:match(
          '^v3\t([^\t]+)\t([^\t]+)\t([^\t]+)\t([nc])\t([^\t]*)\t([a-z]+)$')
      if source ~= 'selection' and source ~= 'autonomous' then scope, source = nil, nil end
    end
    if not scope then
      scope, code, text, kind, preedit, target, previous = line:match(
          '^v2\t([^\t]+)\t([^\t]+)\t([^\t]+)\t([nc])\t([^\t]*)\t%-1\t(%d+)\t(%d+)$')
      target, previous = tonumber(target), tonumber(previous)
      if scope and (not target or not previous or target > store.serial or previous >= target) then scope = nil end
    end
    local legacy_replacement = previous_retraction
    previous_retraction = nil
    if scope and #scope <= 128 and scope:match('^[%w_:%-]+$')
        and valid_code(code, scope:match('^[^:]+')) and text ~= '' and valid_field(text, 512)
        and valid_field(preedit, 256) then
      store.serial = store.serial + 1
      local snapshot = {scope=scope, code=code, text=text, corrected=kind == 'c', preedit=preedit}
      local identity = table.concat({scope, code, kind, preedit}, '\t')
      local entry = find_entry(store, snapshot)
      if target then
        previous_retraction = identity
        local event = active[target]
        if event and not event.retracted and event.entry == entry then
          event.retracted = true
          previous = event.previous
          while active[previous] and active[previous].retracted do previous = active[previous].previous end
          retract_choice(entry, target, previous, event.source)
          local last = active[entry.last]
          if last then entry.corrected, entry.preedit = last.corrected, last.preedit end
        end
      else
        source = source or (legacy_replacement == identity and 'autonomous' or 'selection')
        if offset > (limits[source .. '\t' .. text] or 0) then
          previous = entry and entry.last or 0
          entry = add_choice(store, snapshot, source)
          active[store.serial] = {entry=entry, previous=previous, corrected=snapshot.corrected, preedit=preedit, source=source}
        end
      end
    end
  end
  file:close()
  return true
end

-- Only the settings backend writes the small deletion snapshot. Read its
-- revision at composition boundaries, and replay the journal only on a change.
local function refresh_store(store)
  local file = io.open(store.forgotten_path, 'rb')
  local revision = file and file:read('l')
  if (file and (not revision or not revision:match('^v1\t%x+\r?$')))
      or (store.revision ~= nil and (not revision or store.revision == revision)) then
    if file then file:close() end
    return
  end
  local limits = {}
  if file then
    for line in file:lines() do
      local source, text, offset = line:match('^([a-z]+)\t([^\t]+)\t(%d+)\r?$')
      if (source == 'selection' or source == 'autonomous') and valid_field(text, 512) then
        limits[source .. '\t' .. text] = tonumber(offset)
      end
    end
    file:close()
  end
  local next_store = {path=store.path, values={}, serial=0}
  local loaded, err = replay(next_store, limits)
  if not loaded then warn(store, err); return end
  store.values, store.serial, store.revision = next_store.values, next_store.serial, revision or ''
end

local function load_store(directory)
  if stores[directory] then return stores[directory] end
  local store = {path=directory .. '/mason-learning.tsv', values={}, serial=0,
                 forgotten_path=directory .. '/mason-learning-forgotten.tsv'}
  refresh_store(store)
  stores[directory] = store
  return store
end

local function scope(env)
  local context = env.engine.context
  local value = env.learning_schema .. ':'
  -- Final displayed text belongs to its conversion mode; do not inject a
  -- simplified saved candidate after the user switches to traditional text.
  for _, option in ipairs({'traditionalization', 'mars', 'chinese_english', 'emoji'}) do
    value = value .. (context:get_option(option) and '1' or '0')
  end
  return value
end

function M.prepare(env)
  env.learning_schema = env.engine.schema.schema_id
  env.learning_flexible = M.option(env, 'mason_learning/flexible') == true
  env.learning_correction = M.option(env, 'mason_correction/enabled') == true
  env.learning_store = load_store(rime_api.get_user_data_dir())
  env.learning_revision = env.learning_store.revision
  env.autonomous_enabled = M.option(env, 'mason_learning/autonomous') == true
end

local function sync_history(env)
  local store = env.learning_store
  refresh_store(store)
  if env.learning_revision ~= store.revision then
    -- A pending backspace sequence may refer to a just-forgotten choice.
    autonomous.forget(env)
    env.learning_revision = store.revision
  end
end

local function genuine(candidate)
  return candidate:get_genuine() or candidate
end

local function full_candidate_type(candidate, code)
  if not candidate or candidate.start ~= 0 or candidate._end ~= #code
      or candidate.text == code then return nil end
  local kind = genuine(candidate).type
  if types[kind] then return kind end
end

local function confirmed(context)
  local segment = context.composition:back()
  return segment and segment.status == 'kConfirmed'
end

local function persist(store, text)
  local file, error = io.open(store.path, 'ab')
  if not file then warn(store, error); return false end
  local written, write_error = file:write(text)
  local closed, close_error = file:close()
  if not written or not closed then warn(store, write_error or close_error); return false end
  return true
end

local function choice_line(snapshot, source)
  return table.concat({'v3', snapshot.scope, snapshot.code, snapshot.text,
                       snapshot.corrected and 'c' or 'n', snapshot.preedit, source}, '\t') .. '\n'
end

local function save_choice(store, snapshot, source, retract)
  local line = ''
  if retract then
    line = table.concat({'v2', retract.scope, retract.code, retract.text,
        retract.corrected and 'c' or 'n', retract.preedit, '-1', retract.id, retract.previous}, '\t') .. '\n'
  end
  if not persist(store, line .. choice_line(snapshot, source)) then return nil end
  if retract then
    store.serial = store.serial + 1
    local entry = find_entry(store, retract)
    if entry then retract_choice(entry, retract.id, retract.previous, retract.source) end
  end
  local entry = find_entry(store, snapshot)
  local token = {id=store.serial + 1, previous=entry and entry.last or 0, source=source}
  store.serial = token.id
  add_choice(store, snapshot, source)
  for key, value in pairs(snapshot) do token[key] = value end
  return token
end

local function record(context, env)
  local state, code = env.learning_state, context.input
  if not state or not valid_code(code, env.learning_schema) or context:get_option('ascii_mode')
      or not confirmed(context) then autonomous.forget(env); return end
  if state.commit_seen then return end
  local intent = state.code == code and state.intent or nil
  -- No key intent means a candidate was explicitly selected by the host/mouse.
  -- Programmatic blur commits stay kGuess and are rejected above.
  if intent == 'literal' then autonomous.forget(env); return end
  local candidate = context:get_selected_candidate()
  local text = context:get_commit_text()
  local whole_candidate = full_candidate_type(candidate, code) and text == candidate.text
  -- An IME commit can contain several selected segments. Use the full text
  -- for an edit sequence, but keep ordinary frequency learning scoped to a
  -- single explicit candidate.
  if not valid_field(text, 512) or text == '' or (not whole_candidate and not env.autonomous_enabled) then
    autonomous.forget(env); return
  end
  local preedit = whole_candidate and candidate.preedit or code
  if not valid_field(preedit, 256) then preedit = code end
  local snapshot = {code=code, text=text, preedit=preedit,
      corrected=preedit:find(marker, 1, true) ~= nil, scope=scope(env)}
  state.commit_seen = true -- one commit notifier is one event, even if repeated
  sync_history(env)
  local correction = autonomous.correct(env, snapshot)
  if correction then
    local token = correction.previous
    if not correction.unchanged then token = save_choice(env.learning_store, correction.snapshot, 'autonomous', token) end
    autonomous.remember(env, correction.snapshot, token)
    return
  end
  local token
  if whole_candidate and intent ~= 'automatic' then token = save_choice(env.learning_store, snapshot, 'selection') end
  autonomous.remember(env, snapshot, token)
end

function M.attach(env)
  M.prepare(env)
  local context = env.engine.context
  env.learning_state = {code=context.input, navigated=false}
  env.learning_commit = context.commit_notifier:connect(function(current)
    local ok, error = pcall(record, current, env)
    if not ok then warn(env.learning_store, error) end
  end)
  env.learning_update = context.update_notifier:connect(function(current)
    local state = env.learning_state
    if current.input ~= state.code then
      state.code, state.intent, state.navigated, state.commit_seen = current.input, nil, false, false
    end
  end)
end

function M.detach(env)
  if env.learning_commit then env.learning_commit:disconnect() end
  if env.learning_update then env.learning_update:disconnect() end
end

function M.observe(key, env)
  if key:release() or key.keycode == 0xffd5 then return end
  local context, state = env.engine.context, env.learning_state
  local code = key.keycode
  if context.input == '' and code >= 97 and code <= 122 and not context:get_option('ascii_mode') then
    sync_history(env)
  end
  if env.autonomous_enabled and env.autonomous_last then autonomous.observe(key, env, scope(env)) end
  if not state then return end
  if context.input ~= state.code then
    state.code, state.navigated = context.input, false
  end
  state.intent = nil
  if not valid_code(context.input, env.learning_schema) or not context:has_menu() then return end
  if code == 0xff0d or code == 0xff8d then state.intent = 'literal'; return end
  if key:ctrl() or key:alt() then return end
  if not key:shift() and ((code >= 49 and code <= 57)
      or (code >= 0xffb1 and code <= 0xffb9) or code == 59) then
    state.intent = 'explicit'
  elseif code == 32 and not key:shift() then
    state.intent = state.navigated and 'explicit' or 'automatic'
  elseif code == 0xff52 or code == 0xff54 or code == 0xff55 or code == 0xff56
      or code == 45 or code == 61 or code == 43 or code == 0xffab or code == 0xffad then
    state.navigated = true
  end
end

local function active(entry, env)
  return entry.autonomous > 0 or not entry.corrected or env.learning_correction
end

local function learned_candidate(entry, code, env, quality)
  local candidate = Candidate('mason_learned', 0, #code, entry.text, '')
  candidate.preedit = entry.corrected and not env.learning_correction and code or entry.preedit
  candidate.quality = quality
  return candidate
end

local function emit_all(input, emit)
  for candidate in input:iter() do emit(candidate) end
end

local function emit_ranked(rows, emit)
  local last_learned = 0
  for index, row in ipairs(rows) do
    if row.learned then last_learned = index end
  end
  -- Only defer cloud suggestions that would precede a learned match.
  local deferred = {}
  for index, row in ipairs(rows) do
    if row.cloud and index < last_learned then
      deferred[#deferred + 1] = row.candidate
    else
      emit(row.candidate)
    end
    if index == last_learned then
      for _, candidate in ipairs(deferred) do emit(candidate) end
    end
  end
end

-- The existing final filter calls this function, so user filter patches are
-- untouched and no competing /@next or /@before index needs to be installed.
function M.filter(input, env, emit)
  local context, code = env.engine.context, env.engine.context.input
  local segment = context.composition:back()
  local values = valid_code(code, env.learning_schema) and not context:get_option('ascii_mode')
      and segment and segment.start == 0
      and env.learning_store.values[scope(env) .. '\t' .. code]
  if not values then emit_all(input, emit); return end

  if not env.learning_flexible then
    local preferred, autonomous_count = nil, 0
    for _, entry in pairs(values) do
      if entry.autonomous > 0 then autonomous_count = autonomous_count + 1 end
      if entry.count >= 2 and active(entry, env)
          and (not preferred or entry.last > preferred.last) then preferred = entry end
    end
    if preferred then
      local buffered, first = {}, nil
      for candidate in input:iter() do
        if full_candidate_type(candidate, code) and candidate.text == preferred.text then
          first = candidate; break
        end
        buffered[#buffered + 1] = candidate
        if #buffered == 96 then break end
      end
      -- A plain candidate avoids storing a learned raw code in Rime's own dictionary.
      emit(first or learned_candidate(preferred, code, env, 1.3))
      local additional_autonomous = autonomous_count > (preferred.autonomous > 0 and 1 or 0)
      local ranked = additional_autonomous and env.cloud_matches and next(env.cloud_matches) and {}
      local function other(candidate)
        local kind = full_candidate_type(candidate, code)
        if kind and candidate.text == preferred.text then return end
        if not ranked then emit(candidate); return end
        local entry = kind and values[candidate.text]
        local learned = entry and entry.autonomous > 0
        ranked[#ranked + 1] = {candidate=candidate, learned=learned, cloud=kind == 'mason_cloud' and not learned}
      end
      for _, candidate in ipairs(buffered) do other(candidate) end
      if ranked then
        if #ranked < RANK_LIMIT then
          for candidate in input:iter() do
            other(candidate)
            if #ranked == RANK_LIMIT then break end
          end
        end
        emit_ranked(ranked, emit)
        ranked = nil
      end
      emit_all(input, other)
      return
    end
    if autonomous_count == 0 then emit_all(input, emit); return end
  end

  local flexible = env.learning_flexible
  local buffered, previous, seen = {}, math.huge, {}
  local first_base
  for candidate in input:iter() do
    local quality = candidate.quality
    if quality ~= quality or math.abs(quality) == math.huge then quality = 0 end
    local base = flexible and math.min(quality, previous - .02) or 1.2 - .02 * #buffered
    first_base = first_base or base
    previous = base
    local kind = full_candidate_type(candidate, code)
    local entry = kind and values[candidate.text]
    if kind then seen[candidate.text] = true end
    local count = entry and active(entry, env) and entry.count or 0
    local boost = flexible and math.min(.8, .18 * math.log(1 + count)) or 0
    local learned = count > 0 and (flexible or entry.autonomous > 0)
    buffered[#buffered + 1] = {candidate=candidate, score=base + boost, index=#buffered + 1,
                              learned=learned, cloud=kind == 'mason_cloud' and not learned}
    if #buffered == RANK_LIMIT then break end
  end
  -- One autonomous correction is available even when the original spelling is
  -- absent from the dictionary. Hard pinning still needs two confirmations.
  local missing = {}
  for _, entry in pairs(values) do
    if (entry.autonomous > 0 or entry.count >= 2) and active(entry, env) and not seen[entry.text] then
      missing[#missing + 1] = entry
    end
  end
  table.sort(missing, function(a, b)
    if a.count == b.count then return a.last > b.last end
    return a.count > b.count
  end)
  local injected = {}
  first_base = first_base or 1.2
  for index = 1, math.min(8, #missing) do
    local entry = missing[index]
    local quality = first_base - (flexible and .30 or .01)
    local candidate = learned_candidate(entry, code, env, quality)
    local boost = flexible and math.min(.8, .18 * math.log(1 + entry.count)) or 0
    buffered[#buffered + 1] = {candidate=candidate, score=quality + boost, index=#buffered + 1, learned=true}
    injected[entry.text] = true
  end
  table.sort(buffered, function(a, b)
    if a.score == b.score then return a.index < b.index end
    return a.score > b.score
  end)
  emit_ranked(buffered, emit)
  emit_all(input, function(candidate)
    if not (full_candidate_type(candidate, code) and injected[candidate.text]) then emit(candidate) end
  end)
end

return M
