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
                    kubectl set image deployment/car-rental-server server="car-rental-server:${BUILD_NUMBER}"
                    kubectl rollout status deployment/car-rental-server --timeout=5m
                    kubectl get deployment/car-rental-server -o wide
                    kubectl get pods -l app=car-rental-server                '''
            }
        }
    }
}
