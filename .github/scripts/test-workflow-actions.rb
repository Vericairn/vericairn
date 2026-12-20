# SPDX-License-Identifier: Apache-2.0
# Copyright (c) 2026 Jason Furr

require 'tmpdir'
require 'psych'
require_relative 'check-workflow-actions'

pin = 'actions/checkout@' + 'a' * 40
ids = ' owner=44036562 repository=197814629'
container = 'docker://registry.example.com/tools/image@sha256:' + 'b' * 64
no_fetch = ->(_) { raise 'no GitHub lookup expected' }
Dir.mktmpdir('workflow-actions') do |directory|
  list_path = File.join(directory, 'actions.allow')
  ['other/action', 'actions-lookalike/checkout', 'NuGet/other', 'NuGet/login/other'].each do |action|
    File.write(list_path, "#{pin}#{ids}\n#{action}@#{'a' * 40} owner=1 repository=2\n")
    raise "Unpermitted owner passed: #{action}" if WorkflowActions.check_identities(directory, no_fetch).empty?
    puts "PASS unpermitted action #{action}"
  end

  # CI-08: every GitHub entry records its owner's and repository's ids, positive integers consistent across entries.
  {
    'ids missing' => "#{pin}\n",
    'repository id missing' => "#{pin} owner=44036562\n",
    'ids in the wrong order' => "#{pin} repository=197814629 owner=44036562\n",
    'id zero' => "#{pin} owner=0 repository=197814629\n",
    'id not a number' => "#{pin} owner=actions repository=197814629\n",
    'ids only in a comment' => "#{pin} # owner=44036562 repository=197814629\n",
    'trailing text' => "#{pin}#{ids} extra\n",
    'unpinned GitHub action' => "actions/checkout@v5#{ids}\n",
    'unpinned container' => "docker://registry.example.com/tools/image:latest\n",
    'container with GitHub ids' => "#{container}#{ids}\n",
    'duplicate container digest' => "#{container}\n#{container}\n",
    'duplicate GitHub pin' => "#{pin}#{ids}\n#{pin}#{ids}\n",
    'another revision with other repository id' => "#{pin}#{ids}\nactions/checkout@#{'c' * 40} owner=44036562 repository=5\n",
    'another action with other owner id' => "#{pin}#{ids}\nactions/cache@#{'c' * 40} owner=6 repository=7\n",
  }.each do |name, list|
    File.write(list_path, list)
    raise "#{name}: passed" if WorkflowActions.check_identities(directory, no_fetch).empty?
    puts "PASS #{name}"
  end

  File.write(list_path, "#{container} # review an exact digest\n")
  raise 'A digest-only container should need no GitHub lookup' unless WorkflowActions.check_identities(directory, no_fetch).empty?
  puts 'PASS container digest needs no GitHub identity'

  # The live check compares the recorded ids with the repository GitHub serves under the name, then finds the pinned commit there.
  File.write(list_path, "#{container}\n#{pin}#{ids}\n")
  served = { 'full_name' => 'actions/checkout', 'id' => 197814629, 'owner' => { 'id' => 44036562 } }
  identity_cases = {
    'served as recorded' => [served, { 'sha' => 'a' * 40 }, true],
    're-created under the name' => [served.merge('id' => 900), { 'sha' => 'a' * 40 }, false],
    'owner replaced' => [served.merge('owner' => { 'id' => 901 }), { 'sha' => 'a' * 40 }, false],
    'renamed or transferred' => [nil, { 'sha' => 'a' * 40 }, false],
    'served under another name' => [served.merge('full_name' => 'other/checkout'), { 'sha' => 'a' * 40 }, false],
    'commit absent' => [served, nil, false],
  }
  identity_cases.each do |name, (repository, commit, passes)|
    asked = []
    fetch = lambda do |api|
      asked << api
      api.include?('/commits/') ? commit : repository
    end
    errors = WorkflowActions.check_identities(directory, fetch)
    raise "#{name}: expected #{passes ? 'pass' : 'failure'}, got #{errors.inspect}" unless errors.empty? == passes
    expected = ['repos/actions/checkout']
    expected << "repos/actions/checkout/commits/#{'a' * 40}" if repository == served
    raise "#{name}: asked #{asked.inspect}" unless asked == expected
    puts "PASS identity #{name}"
  end

  File.write(list_path, <<~LIST)
    #{pin}#{ids}
    actions/checkout@#{'c' * 40}#{ids}
    actions/cache@#{'d' * 40} owner=44036562 repository=8
    github/codeql-action/init@#{'e' * 40} owner=9919 repository=3
    NuGet/login@#{'f' * 40} owner=968310 repository=4
  LIST
  repositories = {
    'actions/checkout' => served,
    'actions/cache' => { 'full_name' => 'actions/cache', 'id' => 8, 'owner' => { 'id' => 44036562 } },
    'github/codeql-action' => { 'full_name' => 'github/codeql-action', 'id' => 3, 'owner' => { 'id' => 9919 } },
    'nuget/login' => { 'full_name' => 'NuGet/login', 'id' => 4, 'owner' => { 'id' => 968310 } },
  }
  fetch = ->(api) { api.include?('/commits/') ? { 'sha' => api.split('/').last } : repositories.fetch(api.delete_prefix('repos/').downcase) }
  raise 'Permitted GitHub owners with consistent ids failed' unless WorkflowActions.check_identities(directory, fetch).empty?
  puts 'PASS permitted GitHub owners with consistent ids'

  # Use the same allow-list contents as the committed-tree and push fixture.
  cases = JSON.parse(File.read(File.join(__dir__, 'workflow-identity-cases.json')))
  passing_pins = {
    'consistent IDs' => 4,
    'UTF-8 byte order mark' => 1,
    'leading nonbreaking space' => 1,
    'CR and CRLF line endings' => 2,
  }
  failures = []
  cases.each do |name, lines|
    File.binwrite(list_path, lines.join("\n") + "\n")
    pins = passing_pins.fetch(name, 0)
    requests = []
    observe = lambda do |path|
      requests << path
      fetch.call(path)
    end
    errors = WorkflowActions.check_identities(directory, observe)
    expected = errors.empty? == pins.positive? && requests.size == pins * 2
    puts "#{expected ? 'PASS' : 'FAIL'} recorded identity parity: #{name}"
    failures << "#{name}: #{errors.inspect}, #{requests.size} host reads" unless expected
  end
  raise failures.join("\n") unless failures.empty?

  File.delete(list_path)
  raise 'Missing allow-list passed' if WorkflowActions.check_identities(directory, no_fetch).empty?
  puts 'PASS missing allow list'
end

package = Psych.safe_load(File.read(File.expand_path('../workflows/package.yml', __dir__)))
steps = package.fetch('jobs').fetch('package').fetch('steps')
upload = steps.index do |step|
  step.fetch('uses', '').start_with?('actions/upload-artifact@') && step.dig('with', 'path') == 'dist'
end
smoke = steps.index { |step| step.fetch('run', '').include?('tools/examples/smoke.py') }
raise 'The package job must upload dist before running the examples smoke' unless upload && smoke && upload < smoke
puts 'PASS package artifact precedes the examples smoke'

ci = Psych.safe_load(File.read(File.expand_path('../workflows/ci.yml', __dir__))).fetch('jobs')
declarations = ci.fetch('workflow-policy').fetch('steps').find do |step|
  step.fetch('run', '').include?('tools/surface_coverage.py --declarations-only')
end
build_steps = ci.fetch('build-test').fetch('steps')
build = build_steps.index { |step| step.fetch('name', '') == 'Build' }
inventory = build_steps.index do |step|
  step.fetch('run', '').include?('tools/surface_coverage.py --inputs')
end
asset = 'dist/vericairn-$VERSION-surface-coverage.json'
generate = steps.index do |step|
  step.fetch('run', '').include?('tools/surface_coverage.py --inputs') && step.fetch('run').include?(asset)
end
checksums = steps.index { |step| step.fetch('name', '') == 'Checksums and notes' }
release = Psych.safe_load(File.read(File.expand_path('../workflows/release.yml', __dir__))).fetch('jobs')
draft = release.fetch('draft').fetch('steps').find { |step| step.fetch('name', '') == 'Create the draft release' }

checks = {
  'Required workflow policy validates surface declarations for documentation-only and product changes' =>
    declarations && !declarations.key?('if') && ci.fetch('ci-gate').fetch('needs').include?('workflow-policy'),
  'Build-test validates live inputs once per platform after the Release build' =>
    build && inventory && build < inventory && build_steps[inventory].fetch('if') == 'matrix.share == 1' &&
    build_steps[inventory].fetch('run').include?('surface-coverage-inputs') && ci.fetch('ci-gate').fetch('needs').include?('build-test'),
  'Packaging generates the inventory before checksums and upload' =>
    generate && checksums && upload && generate < checksums && checksums < upload,
  'The release attaches the checksummed surface coverage inventory' =>
    release.fetch('package').fetch('uses') == './.github/workflows/package.yml' &&
    draft.fetch('run').include?(%Q{"#{asset}"})
}
checks.each { |name, passed| puts "#{passed ? 'PASS' : 'FAIL'} #{name}" }
raise 'Surface coverage workflow wiring is incomplete' unless checks.values.all?
