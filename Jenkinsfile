pipeline {
    agent any

    options {
        skipDefaultCheckout()
        disableConcurrentBuilds()
    }

    triggers {
        pollSCM('H/2 * * * *')
    }

    stages {
        stage('Checkout') {
            steps {
                checkout scm
            }
        }

        stage('Tool versions') {
            steps {
                sh '''
                    dotnet --version
                    git --version
                    docker --version
                    docker info
                    kubectl version --client
                '''
            }
        }

        stage('Restore') {
            steps {
                sh 'dotnet restore DistributedSystem.slnx'
            }
        }

        stage('Build') {
            steps {
                sh 'dotnet build DistributedSystem.slnx --configuration Release --no-restore'
            }
        }

        stage('Test') {
            steps {
                sh 'bash Tests/Invoke-JenkinsTests.sh "TestResults/ci-${BUILD_NUMBER}"'
            }
            post {
                always {
                    archiveArtifacts artifacts: "TestResults/ci-${env.BUILD_NUMBER}/**", allowEmptyArchive: true
                }
            }
        }

        stage('Package') {
            steps {
                sh 'docker build -f Server/Dockerfile -t "car-rental-server:${BUILD_NUMBER}" .'
            }
        }

        stage('Deploy') {
            environment {
                KUBECONFIG = "${env.JENKINS_HOME}/.kube/riot-cicd"
            }
            steps {
                sh '''
                    image="car-rental-server:${BUILD_NUMBER}"
                    docker image inspect "$image" --format 'Docker image {{.Id}}'

                    kube() {
                        kubectl --context=docker-desktop --namespace=default "$@"
                    }

                    kube set image deployment/car-rental-server riot-invalid-container="$image"
                    kube rollout status deployment/car-rental-server --timeout=5m
                    deployed_image=$(kube get deployment/car-rental-server \
                        -o jsonpath='{.spec.template.spec.containers[?(@.name=="server")].image}')
                    test "$deployed_image" = "$image"
                    kube get deployment/car-rental-server -o wide
                '''
            }
        }
    }
}
