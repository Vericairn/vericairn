# SPDX-License-Identifier: Apache-2.0
# Copyright (c) 2026 Jason Furr

require 'minitest/autorun'
require 'tmpdir'
require 'fileutils'
require 'open3'
require 'json'
require 'digest'

class CompanionWorkflowTests < Minitest::Test
  def test_backslash_roots_reach_the_unchanged_checker_and_globs_as_forward_slashes
    Dir.mktmpdir('companion workflows-') do |root|
      FileUtils.mkdir_p(File.join(root, '.github/scripts'))
      workflows = File.join(root, '.github/workflows')
      FileUtils.mkdir_p(workflows)
      FileUtils.cp(File.expand_path('../.github/scripts/check-workflow-actions.rb', __dir__), File.join(root, '.github/scripts'))
      commit = 'a' * 40
      action = "actions/example@#{commit}"
      File.binwrite(File.join(workflows, 'actions.allow'), "#{action} owner=1 repository=2\n")
      File.binwrite(File.join(workflows, 'ci.yml'), "jobs: {build: {uses: '#{action}'}}\n")
      adapter = File.expand_path('../tools/Vericairn.DocsTool/workflow-inputs.rb', __dir__)
      forward, error, status = Open3.capture3('ruby', adapter, root.tr('\\', '/'), commit, binmode: true)
      assert status.success?, error
      backward, error, status = Open3.capture3('ruby', adapter, root.tr('/', '\\'), commit, binmode: true)
      assert status.success?, error
      assert_equal forward, backward
      refute_includes backward, "\r"
      document = JSON.parse(backward)
      assert_equal ['.github/scripts/check-workflow-actions.rb', '.github/workflows/actions.allow', '.github/workflows/ci.yml'],
                   document.fetch('sources').map { |source| source.fetch('path') }
      assert_equal [action], document.fetch('uses').map { |use| use.fetch('action') }
    end
  end

  def test_the_existing_parser_observes_quoted_flow_and_folded_uses_but_not_script_text
    Dir.mktmpdir('companion-workflows-') do |root|
      FileUtils.mkdir_p(File.join(root, '.github/scripts'))
      workflows = File.join(root, '.github/workflows')
      FileUtils.mkdir_p(workflows)
      FileUtils.cp(File.expand_path('../.github/scripts/check-workflow-actions.rb', __dir__), File.join(root, '.github/scripts'))
      commit = 'a' * 40
      action = "actions/example@#{commit}"
      container = 'docker://registry.example.com/example@sha256:' + 'b' * 64
      local = './.github/actions/example'
      File.write(File.join(workflows, 'actions.allow'), "#{action} owner=1 repository=2 # fixture\n#{container}\n")
      File.write(File.join(workflows, 'ci.yml'), <<~YAML)
        jobs:
          build:
            steps:
              - {'uses': '#{action}'}
              - uses: &pin >-
                  #{action}
              - run: |
                  uses: fake/action@main
              - uses: *pin
              - uses: #{container}
              - uses: #{local}
                with:
                  uses: an application input
      YAML
      output, error, status = Open3.capture3('ruby', File.expand_path('../tools/Vericairn.DocsTool/workflow-inputs.rb', __dir__), root, commit)
      assert status.success?, error
      document = JSON.parse(output)
      assert_equal [action, container], document.fetch('allowed')
      assert_equal [4, 5, 9, 10, 11], document.fetch('uses').map { |u| u.fetch('line') }
      assert_equal [action, action, action, container, local], document.fetch('uses').map { |u| u.fetch('action') }
      document.fetch('sources').each do |source|
        assert_equal "sha256:#{Digest::SHA256.file(File.join(root, source.fetch('path'))).hexdigest}", source.fetch('hash')
      end
      File.write(File.join(workflows, 'ci.yml'), "jobs: {build: {uses: actions/example@main}}\n")
      output, _error, status = Open3.capture3('ruby', File.expand_path('../tools/Vericairn.DocsTool/workflow-inputs.rb', __dir__), root, commit)
      refute status.success?
      assert_empty output
    end
  end

  def test_the_default_list_reports_the_same_pins_across_accepted_formats
    Dir.mktmpdir('companion-workflows-') do |root|
      source = File.expand_path('../.github', __dir__)
      scripts = File.join(root, '.github/scripts')
      FileUtils.mkdir_p(scripts)
      FileUtils.cp(File.join(source, 'scripts/check-workflow-actions.rb'), scripts)
      FileUtils.cp_r(File.join(source, 'workflows'), File.join(root, '.github'))

      list = File.join(root, '.github/workflows/actions.allow')
      bytes = File.binread(list).force_encoding(Encoding::UTF_8)
      lines = bytes.split(/\r\n|\r|\n/)
      padded = lines.map { |line| "\u00A0#{line.partition('#').first}\u2003" }
      adapter = File.expand_path('../tools/Vericairn.DocsTool/workflow-inputs.rb', __dir__)
      command = ['ruby', adapter, root, 'a' * 40]

      output, error, status = Open3.capture3(*command, binmode: true)
      assert status.success?, error
      expected = JSON.parse(output).fetch('allowed')
      refute_empty expected

      {
        'UTF-8 byte order mark' => "\uFEFF#{bytes}",
        'CRLF lines' => lines.join("\r\n") + "\r\n",
        'CR lines' => lines.join("\r") + "\r",
        'Unicode whitespace at the edges' => padded.join("\n") + "\n"
      }.each do |format, contents|
        File.binwrite(list, contents)
        output, error, status = Open3.capture3(*command, binmode: true)
        assert status.success?, "#{format}: #{error}"
        assert_equal expected, JSON.parse(output).fetch('allowed'), format
      end
    end
  end
end
